using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Catalog;
using Track = Shazim.Core.Models.Track;
using Shazim.Core.Services;

namespace Shazim.App.Views;

/// <summary>
/// Artist page: photo, top songs, albums and singles, similar artists (Deezer's public catalogue),
/// and how often the user Shazamed them. Similar artists open in the same page; Back walks back.
/// </summary>
public partial class ArtistView : UserControl
{
    private const int AlbumsShown = 12;

    private readonly DeezerCatalogService _catalog;
    private readonly LibraryService _library;
    private readonly PlayerService _player;
    private readonly ConcertService _concerts;
    private readonly SettingsService _settings;
    private readonly ArtworkConverter _art = new();
    private readonly Stack<string> _history = new();
    private CancellationTokenSource? _cts;
    private CatalogArtist? _artist;
    private List<TopRow> _top = new();
    private List<AlbumCard> _albums = new();
    private string _name = "";

    public ArtistView(IServiceProvider services)
    {
        _catalog = services.GetRequiredService<DeezerCatalogService>();
        _library = services.GetRequiredService<LibraryService>();
        _player = services.GetRequiredService<PlayerService>();
        _concerts = services.GetRequiredService<ConcertService>();
        _settings = services.GetRequiredService<SettingsService>();
        InitializeComponent();
        _player.PropertyChanged += OnPlayerChanged;
        Unloaded += (_, _) => _player.PropertyChanged -= OnPlayerChanged;
        Loaded += (_, _) => { _player.PropertyChanged -= OnPlayerChanged; _player.PropertyChanged += OnPlayerChanged; SyncRows(); };
    }

    /// <summary>Back was pressed with no artist left to go back to.</summary>
    public event EventHandler? BackRequested;

    /// <summary>Opens an artist from anywhere (forgets the artists visited before).</summary>
    public Task ShowAsync(string artist)
    {
        _history.Clear();
        return LoadAsync(artist);
    }

    private async Task LoadAsync(string artist)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _name = TrackExtrasService.MainArtist(artist);
        _artist = null;
        Scroller.ScrollToTop();
        NameText.Text = _name;
        PictureInitial.Text = Initial(_name);
        PictureBrush.ImageSource = null;
        Backdrop.Source = null;
        FansText.Text = "";
        TopList.ItemsSource = null;
        AlbumList.ItemsSource = null;
        RelatedList.ItemsSource = null;
        TopSection.Visibility = AlbumSection.Visibility = RelatedSection.Visibility = ConcertSection.Visibility = Visibility.Collapsed;
        ConcertList.ItemsSource = null;
        PlayAllButton.IsEnabled = ShuffleButton.IsEnabled = false;
        DeezerButton.Visibility = Visibility.Collapsed;
        ShowStatus("IconMusicNotes", Loc.T("artist.loading"), "");
        _ = ShowMineAsync(_name);

        try
        {
            var found = await _catalog.FindArtistAsync(_name, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (found == null)
            {
                ShowStatus("IconMagnifyingGlass", Loc.T("artist.not_found_title"), Loc.F("artist.not_found_text", _name));
                return;
            }
            _artist = found;
            NameText.Text = found.Name;
            if (found.Fans > 0) FansText.Text = Loc.F("artist.fans", found.Fans.ToString("N0", Loc.Instance.Culture));
            if (_art.Convert(found.PictureUrl, typeof(ImageSource), "180", null!) is ImageSource pic)
            {
                PictureBrush.ImageSource = pic;
                Backdrop.Source = _art.Convert(found.PictureUrl, typeof(ImageSource), "120", null!) as ImageSource;
            }
            DeezerButton.Visibility = string.IsNullOrEmpty(found.Link) ? Visibility.Collapsed : Visibility.Visible;
            _ = ShowConcertsAsync(found.Name, cts.Token);

            var top = _catalog.TopTracksAsync(found.Id, 10, cts.Token);
            var albums = _catalog.AlbumsAsync(found.Id, 60, cts.Token);
            var related = _catalog.RelatedAsync(found.Id, 12, cts.Token);
            await Task.WhenAll(top, albums, related);
            if (cts.IsCancellationRequested) return;

            var favorites = await _library.GetFavoritesAsync();
            _top = (await top).Select((t, i) => new TopRow(i + 1, new TrackItem(t) { IsFavorite = IsLiked(t, favorites) })).ToList();
            TopList.ItemsSource = _top;
            TopSection.Visibility = _top.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            PlayAllButton.IsEnabled = ShuffleButton.IsEnabled = _top.Count > 0;
            SyncRows();

            _albums = (await albums).Select(a => new AlbumCard(a)).ToList();
            AlbumList.ItemsSource = _albums.Take(AlbumsShown).ToList();
            MoreAlbumsButton.Visibility = _albums.Count > AlbumsShown ? Visibility.Visible : Visibility.Collapsed;
            AlbumSection.Visibility = _albums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var others = (await related).Select(a => new ArtistCard(a)).ToList();
            RelatedList.ItemsSource = others;
            RelatedSection.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            StatusPanel.Visibility = _top.Count + _albums.Count + others.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            if (StatusPanel.Visibility == Visibility.Visible)
                ShowStatus("IconMagnifyingGlass", Loc.T("artist.not_found_title"), Loc.F("artist.not_found_text", _name));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (!cts.IsCancellationRequested) ShowStatus("IconGlobe", Loc.T("search.offline_title"), Loc.T("search.offline_text"));
        }
    }

    /// <summary>"Shazimed 12 times · 4 songs in your library".</summary>
    private async Task ShowMineAsync(string artist)
    {
        MineText.Text = "";
        try
        {
            var key = DeezerCatalogService.Fold(artist);
            var mine = (await _library.GetAllAsync()).Where(t => DeezerCatalogService.Fold(TrackExtrasService.MainArtist(t.Artist)) == key).ToList();
            if (_name != artist || mine.Count == 0) return;
            int times = mine.Sum(t => t.DetectionCount);
            MineText.Text = times > 0
                ? Loc.F("artist.mine_shazimed", Formats.Times(times), mine.Count)
                : Loc.F("artist.mine_songs", mine.Count);
        }
        catch (Exception) { /* the library is only a bonus here */ }
    }

    /// <summary>The next concerts (worldwide), those near the user flagged. Without a key: a link to the settings.</summary>
    private async Task ShowConcertsAsync(string artist, CancellationToken ct)
    {
        if (!_concerts.HasKey)
        {
            ConcertHint.Text = Loc.T("concerts.artist_need_key");
            ConcertHint.Visibility = ConcertSection.Visibility = Visibility.Visible;
            return;
        }
        ConcertHint.Visibility = Visibility.Collapsed;
        try
        {
            var list = await _concerts.ForArtistAsync(artist, null, ct);
            if (ct.IsCancellationRequested || list.Count == 0) return;
            var c = _settings.GetSettings().Concerts;
            var country = c.Country.Length == 2 ? c.Country : ChartsService.HomeCountry();
            ConcertList.ItemsSource = list.Take(8).Select(x => new ConcertRow(x, ConcertService.IsNear(x, c.City, country))).ToList();
            ConcertSection.Visibility = Visibility.Visible;
        }
        catch (ConcertKeyRejectedException)
        {
            if (ct.IsCancellationRequested) return;
            ConcertHint.Text = Loc.T("concerts.key_rejected_title");
            ConcertHint.Visibility = ConcertSection.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or OperationCanceledException) { }
    }

    private void ConcertHint_Click(object sender, MouseButtonEventArgs e) => App.Current.ShowConcertSettings();

    private void Tickets_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ConcertRow row) Shell.Open(row.Concert.Url);
    }

    private void ShowStatus(string icon, string title, string text)
    {
        StatusIcon.Data = IconView.Get(icon);
        StatusTitle.Text = title;
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
    }

    private static string Initial(string name)
    {
        foreach (var c in name) if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
        return "♪";
    }

    private static bool IsLiked(Track t, List<Track> favorites) =>
        favorites.Any(f => f.Id == t.Id ||
            (string.Equals(f.Artist, t.Artist, StringComparison.OrdinalIgnoreCase) && string.Equals(f.Title, t.Title, StringComparison.OrdinalIgnoreCase)));

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying)) SyncRows();
    }

    private void SyncRows()
    {
        foreach (var r in _top) r.Item.SyncWith(_player);
    }

    // ===== Events =====

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count > 0) _ = LoadAsync(_history.Pop());
        else BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void PlayAll_Click(object sender, RoutedEventArgs e)
    {
        if (_top.Count > 0) _player.PlayList(_top.Select(r => r.Item.Track).ToList());
    }

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_top.Count > 0) _player.ShuffleAll(_top.Select(r => r.Item.Track).ToList());
    }

    private void Deezer_Click(object sender, RoutedEventArgs e) => Shell.OpenPlatform(_artist?.Link);

    private void Top_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source)
            for (var d = source; d != null && d != sender; d = VisualTreeHelper.GetParent(d))
                if (d is ButtonBase) return;
        if ((sender as FrameworkElement)?.DataContext is not TopRow row) return;
        if (row.Item.IsCurrent) { _player.TogglePlay(); return; }
        _player.PlayList(_top.Select(r => r.Item.Track).ToList(), _top.IndexOf(row));
    }

    private void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TopRow row } b) PlaylistMenu.Open(b, row.Item.Track);
    }

    private void Enqueue_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TopRow row) _player.Enqueue(row.Item.Track);
    }

    private async void Like_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not TopRow row) return;
        var item = row.Item;
        bool like = !item.IsFavorite;
        item.IsFavorite = like;
        try { item.IsFavorite = (await _library.LikeAsync(item.Track, like)).IsFavorite; }
        catch (Exception) { item.IsFavorite = !like; }
        if (sender is ToggleButton tb)
        {
            tb.IsChecked = item.IsFavorite;
            if (item.IsFavorite && !Shell.ReduceMotion) PlayerBar.Pop(tb);
        }
    }

    private void MoreAlbums_Click(object sender, RoutedEventArgs e)
    {
        AlbumList.ItemsSource = _albums;
        MoreAlbumsButton.Visibility = Visibility.Collapsed;
    }

    /// <summary>Plays the album (or single) in order.</summary>
    private async void Album_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AlbumCard card || sender is not Button b) return;
        b.IsEnabled = false;
        try
        {
            var tracks = await _catalog.AlbumTracksAsync(card.Album);
            if (tracks.Count > 0) _player.PlayList(tracks);
            else PlaylistMenu.Flash(b, Loc.T("artist.album_empty"));
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            PlaylistMenu.Flash(b, Loc.T("search.offline_title"));
        }
        finally { b.IsEnabled = true; }
    }

    private void Related_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ArtistCard card) return;
        if (_name.Length > 0) _history.Push(_name);
        _ = LoadAsync(card.Name);
    }

    // ===== Rows =====

    public sealed record TopRow(int Rank, TrackItem Item);

    public sealed class AlbumCard
    {
        public AlbumCard(CatalogAlbum album) => Album = album;
        public CatalogAlbum Album { get; }
        public string Title => Album.Title;
        public string CoverUrl => Album.CoverUrl;
        public string Subtitle => string.Join(" · ", new[] { Album.Year, KindLabel(Album.Kind) }.Where(s => s.Length > 0));

        private static string KindLabel(string kind) => kind switch
        {
            "single" => Loc.T("artist.kind_single"),
            "ep" => "EP",
            "compile" => Loc.T("artist.kind_compilation"),
            _ => Loc.T("artist.kind_album")
        };
    }

    public sealed class ArtistCard
    {
        public ArtistCard(CatalogArtist artist) => Artist = artist;
        public CatalogArtist Artist { get; }
        public string Name => Artist.Name;
        public string PictureUrl => Artist.PictureUrl;
        public string Initial => ArtistView.Initial(Artist.Name);
    }
}
