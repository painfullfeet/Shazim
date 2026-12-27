using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Catalog;
using Shazim.Core.Services;

namespace Shazim.App.Views;

/// <summary>Search any song (iTunes catalogue), play it in full, like it into the library.</summary>
public partial class SearchView : UserControl, IRefreshable
{
    private readonly CatalogSearchService _catalog;
    private readonly MusicSearch _search;
    private readonly LibraryService _library;
    private readonly PlayerService _player;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private List<TrackItem> _items = new();
    private CancellationTokenSource? _cts;
    private string _lastQuery = "";

    public SearchView(IServiceProvider services)
    {
        _catalog = services.GetRequiredService<CatalogSearchService>();
        _search = services.GetRequiredService<MusicSearch>();
        _library = services.GetRequiredService<LibraryService>();
        _player = services.GetRequiredService<PlayerService>();
        _settings = services.GetRequiredService<SettingsService>();
        _suggestions = services.GetRequiredService<SuggestionService>();
        _newReleases = services.GetRequiredService<NewReleasesService>();
        _deezer = services.GetRequiredService<DeezerCatalogService>();
        _charts = services.GetRequiredService<ChartsService>();
        _concerts = services.GetRequiredService<ConcertService>();
        InitializeComponent();
        FillChartCountries();

        // By lyrics: one search when Enter is pressed (each one asks several services), not at every key.
        _debounce.Tick += async (_, _) => { _debounce.Stop(); if (!ByLyrics) await SearchAsync(QueryBox.Text, remember: false); };
        _player.PropertyChanged += OnPlayerChanged;
        _library.Changed += (_, _) => { _suggestions.Invalidate(); Dispatcher.BeginInvoke(SyncFavoritesAsync); };
        ShowStatus("IconMagnifyingGlass", Loc.T("search.start_title"), Loc.T("search.start_text"));
        UpdateRecent();
        Loaded += (_, _) => QueryBox.Focus();
        _ = ShowSuggestionsAsync();
        _ = UpdateReleasesBadgeAsync();
    }

    private readonly SuggestionService _suggestions;
    private readonly NewReleasesService _newReleases;
    private readonly DeezerCatalogService _deezer;
    private readonly ChartsService _charts;
    private readonly ConcertService _concerts;

    public Task RefreshAsync()
    {
        Dispatcher.BeginInvoke(() => QueryBox.Focus(), DispatcherPriority.Input);
        if (_lastQuery.Length == 0 && QueryBox.Text.Trim().Length < 2) _ = ShowSuggestionsAsync();
        return Task.CompletedTask;
    }

    /// <summary>Empty search: "For you", picked from recent listens.</summary>
    private async Task ShowSuggestionsAsync()
    {
        ArtistsPanel.Visibility = Visibility.Collapsed;
        DiscoverBar.Visibility = Visibility.Visible;
        DiscoveryRow.Visibility = Visibility.Collapsed;
        ChartCountryCombo.Visibility = TabTop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabReleases.IsChecked == true) { await ShowReleasesAsync(); return; }
        if (TabTop.IsChecked == true) { await ShowChartAsync(); return; }
        if (TabConcerts.IsChecked == true) { await ShowConcertsAsync(); return; }
        SuggestTitle.Text = Loc.T("search.for_you");
        if (_items.Count == 0) ShowStatus("IconMagnifyingGlass", Loc.T("search.for_you_loading"), "");
        Suggestions s;
        try { s = await _suggestions.GetAsync(); }
        catch (Exception) { s = new Suggestions(Array.Empty<Core.Models.Track>(), Array.Empty<string>()); }
        if (_lastQuery.Length > 0 || QueryBox.Text.Trim().Length >= 2 || TabForYou.IsChecked != true) return; // the user typed or switched meanwhile
        if (s.Tracks.Count == 0)
        {
            SuggestHeader.Visibility = Visibility.Collapsed;
            ShowStatus("IconMagnifyingGlass", Loc.T("search.start_title"), Loc.T("search.start_text"));
            return;
        }
        var favorites = await _library.GetFavoritesAsync();
        _items = s.Tracks.Select(t => new TrackItem(t) { IsFavorite = IsLiked(t, favorites) }).ToList();
        foreach (var i in _items) i.SyncWith(_player);
        ResultList.ItemsSource = _items;
        SuggestBasedOn.Text = Loc.F("search.for_you_based", string.Join(", ", s.BasedOn));
        ShowDiscoveryRow();
        SuggestHeader.Visibility = Visibility.Visible;
        StatusPanel.Visibility = ReleasesPanel.Visibility = Visibility.Collapsed;
        ResultList.Visibility = Visibility.Visible;
    }

    // ===== Familiar ↔ discovery, and "don't suggest this artist" =====

    private bool _fillingDiscovery;

    private void ShowDiscoveryRow()
    {
        var p = _settings.GetSettings().Player;
        _fillingDiscovery = true;
        DiscoverySlider.Value = p.Discovery;
        _fillingDiscovery = false;
        UnblockButton.Content = Loc.F("discovery.unblock", p.BlockedArtists.Count);
        UnblockButton.Visibility = p.BlockedArtists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DiscoveryRow.Visibility = Visibility.Visible;
    }

    private bool ForYouShown => TabForYou.IsChecked == true && _lastQuery.Length == 0 && DiscoverBar.Visibility == Visibility.Visible;

    private async Task ReloadSuggestionsAsync()
    {
        _suggestions.Invalidate();
        _items = new();
        await ShowSuggestionsAsync();
    }

    private async void Discovery_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_fillingDiscovery || !IsLoaded) return;
        var s = _settings.GetSettings();
        if (Math.Abs(s.Player.Discovery - e.NewValue) < 0.01) return;
        s.Player.Discovery = e.NewValue;
        _settings.Save();
        await ReloadSuggestionsAsync();
    }

    private void ResultList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var item = (e.OriginalSource as FrameworkElement)?.DataContext as TrackItem;
        if (!ForYouShown || item == null) { e.Handled = true; return; }
        ResultList.SelectedItem = item;
        BlockArtistItem.Header = Loc.F("discovery.block", Core.Services.TrackExtrasService.MainArtist(item.Track.Artist));
        BlockArtistItem.Tag = item;
    }

    private async void BlockArtist_Click(object sender, RoutedEventArgs e)
    {
        if (BlockArtistItem.Tag is not TrackItem item) return;
        var artist = Core.Services.TrackExtrasService.MainArtist(item.Track.Artist);
        if (string.IsNullOrWhiteSpace(artist)) return;
        var s = _settings.GetSettings();
        if (!s.Player.BlockedArtists.Contains(artist, StringComparer.OrdinalIgnoreCase)) s.Player.BlockedArtists.Add(artist);
        _settings.Save();
        await ReloadSuggestionsAsync();
    }

    private async void Unblock_Click(object sender, RoutedEventArgs e)
    {
        var s = _settings.GetSettings();
        if (s.Player.BlockedArtists.Count == 0) return;
        var answer = MessageBox.Show(Window.GetWindow(this)!, Loc.F("discovery.unblock_confirm", string.Join(", ", s.Player.BlockedArtists.Take(20))),
            Loc.T("search.for_you"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        s.Player.BlockedArtists.Clear();
        _settings.Save();
        await ReloadSuggestionsAsync();
    }

    /// <summary>Dev tool: types a query and searches.</summary>
    internal async void DevSearch(string query)
    {
        QueryBox.Text = query;
        _debounce.Stop();
        await SearchAsync(query, remember: false);
    }

    internal void DevPlay(int index)
    {
        if (index < _items.Count) Play(_items[index]);
    }

    private void UpdateRecent()
    {
        var recent = _settings.GetSettings().Player.RecentSearches;
        RecentList.ItemsSource = recent.ToList();
        RecentPanel.Visibility = recent.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Remember(string query)
    {
        var p = _settings.GetSettings().Player;
        p.RecentSearches.RemoveAll(q => string.Equals(q, query, StringComparison.OrdinalIgnoreCase));
        p.RecentSearches.Insert(0, query);
        if (p.RecentSearches.Count > 8) p.RecentSearches.RemoveRange(8, p.RecentSearches.Count - 8);
        _settings.Save();
        UpdateRecent();
    }

    private async Task SearchAsync(string query, bool remember)
    {
        query = query.Trim();
        if (query.Length < 2)
        {
            _cts?.Cancel();
            _lastQuery = "";
            ResultList.ItemsSource = _items = new();
            await ShowSuggestionsAsync();
            return;
        }
        SuggestHeader.Visibility = DiscoverBar.Visibility = ReleasesPanel.Visibility = ConcertsPanel.Visibility = Visibility.Collapsed;
        if (query == _lastQuery) { if (remember && _items.Count > 0) Remember(query); return; }

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _lastQuery = query;
        if (ByLyrics) ArtistsPanel.Visibility = Visibility.Collapsed;
        if (_items.Count == 0 || ByLyrics) ShowStatus(ByLyrics ? "IconLyrics" : "IconMagnifyingGlass", Loc.T(ByLyrics ? "search.lyrics_searching" : "search.searching"), "");
        try
        {
            var (artists, tracks) = ByLyrics ? new MusicSearch.Found(new(), await SearchByLyricsAsync(query, cts.Token)) : await _search.SearchAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            ArtistsList.ItemsSource = artists;
            ArtistsPanel.Visibility = artists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var favorites = await _library.GetFavoritesAsync();
            _items = tracks.Select(t => new TrackItem(t) { IsFavorite = IsLiked(t, favorites) }).ToList();
            foreach (var i in _items) i.SyncWith(_player);
            ResultList.ItemsSource = _items;
            if (_items.Count == 0) ShowStatus(ByLyrics ? "IconLyrics" : "IconMagnifyingGlass", Loc.T("home.no_result"),
                ByLyrics ? Loc.T("search.lyrics_none") : Loc.F("lib.no_match", query));
            else
            {
                StatusPanel.Visibility = Visibility.Collapsed;
                ResultList.Visibility = Visibility.Visible;
                if (remember) Remember(query);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (cts.IsCancellationRequested) return;
            _lastQuery = "";
            ArtistsPanel.Visibility = Visibility.Collapsed;
            ShowStatus("IconGlobe", Loc.T("search.offline_title"), Loc.T("search.offline_text"));
        }
    }

    private void FoundArtist_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CatalogArtist a) return;
        Remember(a.Name);
        App.Current.ShowArtist(a.Name);
    }

    private bool ByLyrics => ModeLyrics.IsChecked == true;

    /// <summary>Songs whose lyrics contain the words, then found in the catalog so they can be played.</summary>
    private async Task<List<Core.Models.Track>> SearchByLyricsAsync(string phrase, CancellationToken ct)
    {
        var finder = App.Current.Services.GetRequiredService<Core.Lyrics.LyricsFinder>();
        var hits = await finder.FindAsync(phrase, ct) ?? throw new System.Net.Http.HttpRequestException("lyrics search offline");
        var lookups = hits.Select(async h =>
        {
            try
            {
                var found = await _catalog.SearchAsync($"{h.Artist} {h.Title}", ct);
                return found.FirstOrDefault(t => Same(t.Artist, h.Artist) && Same(t.Title, h.Title)) ?? found.FirstOrDefault();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
        });
        var tracks = (await Task.WhenAll(lookups)).Where(t => t != null).Select(t => t!).ToList();
        return tracks.GroupBy(t => t.Id).Select(g => g.First()).ToList();
    }

    private static bool Same(string a, string b)
    {
        static string F(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        string x = F(a), y = F(b);
        return x.Length > 0 && y.Length > 0 && (x.Contains(y) || y.Contains(x));
    }

    private async void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return; // also raised while the page is being built, before the other button exists
        Placeholder.Text = Loc.T(ByLyrics ? "search.placeholder_lyrics" : "search.placeholder");
        _lastQuery = ""; // same words, other kind of search
        await SearchAsync(QueryBox.Text, remember: false);
    }

    private static bool IsLiked(Core.Models.Track t, List<Core.Models.Track> favorites) =>
        favorites.Any(f => f.Id == t.Id ||
            (string.Equals(f.Artist, t.Artist, StringComparison.OrdinalIgnoreCase) && string.Equals(f.Title, t.Title, StringComparison.OrdinalIgnoreCase)));

    private async void SyncFavoritesAsync()
    {
        if (_items.Count == 0) return;
        var favorites = await _library.GetFavoritesAsync();
        foreach (var i in _items) i.IsFavorite = IsLiked(i.Track, favorites);
    }

    private void ShowStatus(string icon, string title, string text)
    {
        StatusIcon.Data = IconView.Get(icon);
        StatusTitle.Text = title;
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
        ResultList.Visibility = Visibility.Collapsed;
        ReleasesPanel.Visibility = ConcertsPanel.Visibility = Visibility.Collapsed;
        StatusAction.Visibility = Visibility.Collapsed;
    }

    /// <summary>The status with a button that opens the concerts settings.</summary>
    private void ShowStatusWithSettings(string icon, string title, string text)
    {
        ShowStatus(icon, title, text);
        StatusAction.Content = Loc.T("concerts.open_settings");
        StatusAction.Visibility = Visibility.Visible;
    }

    private void StatusAction_Click(object sender, RoutedEventArgs e) => App.Current.ShowConcertSettings();

    // ===== Concerts near the user =====

    private async Task ShowConcertsAsync()
    {
        var c = _settings.GetSettings().Concerts;
        var country = c.Country.Length == 2 ? c.Country : ChartsService.HomeCountry();
        var where = c.City.Length > 0 ? c.City : CountryName(country);
        SuggestTitle.Text = Loc.F("concerts.title", where);
        SuggestBasedOn.Text = Loc.T("concerts.subtitle");
        SuggestHeader.Visibility = Visibility.Visible;
        if (!_concerts.HasKey)
        {
            ShowStatusWithSettings("IconTicket", Loc.T("concerts.need_key_title"), Loc.T("concerts.need_key_text"));
            return;
        }
        ShowStatus("IconTicket", Loc.T("concerts.loading"), "");
        List<Concert> list;
        try
        {
            var artists = NewReleasesService.PickArtists(await _library.GetAllAsync(), DateTime.UtcNow, 15);
            list = await _concerts.NearAsync(artists, c.City, country);
        }
        catch (ConcertKeyRejectedException)
        {
            if (TabConcerts.IsChecked == true) ShowStatusWithSettings("IconTicket", Loc.T("concerts.key_rejected_title"), Loc.T("concerts.key_rejected_text"));
            return;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (TabConcerts.IsChecked == true && _lastQuery.Length == 0) ShowStatus("IconGlobe", Loc.T("search.offline_title"), Loc.T("search.offline_text"));
            return;
        }
        if (TabConcerts.IsChecked != true || _lastQuery.Length > 0 || QueryBox.Text.Trim().Length >= 2) return;
        if (list.Count == 0)
        {
            ShowStatusWithSettings("IconTicket", Loc.T("concerts.none_title"), Loc.F("concerts.none_text", where));
            return;
        }
        ConcertsList.ItemsSource = list.Select(x => new ConcertRow(x)).ToList();
        StatusPanel.Visibility = Visibility.Collapsed;
        ConcertsPanel.Visibility = Visibility.Visible;
    }

    private void ConcertArtist_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ConcertRow row) App.Current.ShowArtist(row.Concert.Artist);
    }

    private void ConcertTickets_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ConcertRow row) Shell.Open(row.Concert.Url);
    }

    // ===== Top songs of a country =====

    private bool _fillingCountries;

    private void FillChartCountries()
    {
        _fillingCountries = true;
        var saved = _settings.GetSettings().Player.ChartCountry;
        var home = ChartsService.HomeCountry();
        var codes = ChartsService.Countries.Contains(home) ? ChartsService.Countries : ChartsService.Countries.Prepend(home).ToArray();
        var items = codes.Select(c => new ComboBoxItem { Content = CountryName(c), Tag = c })
                         .OrderBy(i => (string)i.Tag == home ? 0 : 1).ThenBy(i => (string)i.Content, StringComparer.CurrentCultureIgnoreCase).ToList();
        ChartCountryCombo.ItemsSource = items;
        ChartCountryCombo.SelectedItem = items.FirstOrDefault(i => (string)i.Tag == (saved.Length == 2 ? saved : home)) ?? items[0];
        _fillingCountries = false;
    }

    private static string CountryName(string code)
    {
        try { return new System.Globalization.RegionInfo(code).DisplayName; }
        catch (ArgumentException) { return code; }
    }

    private string ChartCountry => (ChartCountryCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? ChartsService.HomeCountry();

    private void ChartCountry_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingCountries || !IsInitialized) return;
        _settings.GetSettings().Player.ChartCountry = ChartCountry;
        _settings.Save();
        _items = new();
        _ = ShowSuggestionsAsync();
    }

    private async Task ShowChartAsync()
    {
        var country = ChartCountry;
        SuggestTitle.Text = Loc.F("charts.title", CountryName(country));
        SuggestBasedOn.Text = Loc.T("charts.subtitle");
        SuggestHeader.Visibility = Visibility.Visible;
        if (_items.Count == 0) ShowStatus("IconChartBar", Loc.T("charts.loading"), "");
        List<Core.Models.Track> tracks;
        try { tracks = await _charts.TopAsync(country); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (TabTop.IsChecked == true && _lastQuery.Length == 0) ShowStatus("IconGlobe", Loc.T("search.offline_title"), Loc.T("search.offline_text"));
            return;
        }
        if (TabTop.IsChecked != true || ChartCountry != country || _lastQuery.Length > 0 || QueryBox.Text.Trim().Length >= 2) return;
        if (tracks.Count == 0) { ShowStatus("IconChartBar", Loc.T("charts.empty"), ""); return; }
        var favorites = await _library.GetFavoritesAsync();
        _items = tracks.Select(t => new TrackItem(t) { IsFavorite = IsLiked(t, favorites) }).ToList();
        foreach (var i in _items) i.SyncWith(_player);
        ResultList.ItemsSource = _items;
        StatusPanel.Visibility = ReleasesPanel.Visibility = Visibility.Collapsed;
        ResultList.Visibility = Visibility.Visible;
    }

    // ===== New releases of the library's artists =====

    private List<ReleaseCard> _releaseCards = new();

    /// <summary>Opens the "New releases" tab (from the notification).</summary>
    public void ShowReleasesTab()
    {
        QueryBox.Clear();
        if (TabReleases.IsChecked == true) _ = ShowSuggestionsAsync();
        else TabReleases.IsChecked = true;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        _items = new();
        ResultList.ItemsSource = null;
        SuggestHeader.Visibility = Visibility.Collapsed;
        _ = ShowSuggestionsAsync();
    }

    private async Task ShowReleasesAsync()
    {
        SuggestTitle.Text = Loc.T("releases.title");
        SuggestBasedOn.Text = Loc.T("releases.subtitle");
        SuggestHeader.Visibility = Visibility.Visible;
        ResultList.Visibility = Visibility.Collapsed;
        if (_releaseCards.Count == 0) ShowStatus("IconMusicNotes", Loc.T("releases.loading"), "");
        IReadOnlyList<NewRelease> releases;
        try { releases = await _newReleases.GetAsync(); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (TabReleases.IsChecked == true && _lastQuery.Length == 0) ShowStatus("IconGlobe", Loc.T("search.offline_title"), Loc.T("search.offline_text"));
            return;
        }
        if (TabReleases.IsChecked != true || _lastQuery.Length > 0 || QueryBox.Text.Trim().Length >= 2) return;
        _releaseCards = releases.Select(r => new ReleaseCard(r)).ToList();
        ShowReleasesBadge(_releaseCards.Count(c => c.IsThisWeek));
        if (_releaseCards.Count == 0)
        {
            ShowStatus("IconMusicNotes", Loc.T("releases.none_title"), Loc.T("releases.none_text"));
            return;
        }
        ReleasesList.ItemsSource = _releaseCards;
        StatusPanel.Visibility = Visibility.Collapsed;
        ReleasesPanel.Visibility = Visibility.Visible;
    }

    private async Task UpdateReleasesBadgeAsync()
    {
        try
        {
            await Task.Delay(1500); // after the suggestions
            var releases = await _newReleases.GetAsync();
            ShowReleasesBadge(releases.Count(r => ReleaseCard.DaysAgo(r) <= 7));
        }
        catch (Exception) { /* offline: no badge */ }
    }

    private void ShowReleasesBadge(int count)
    {
        ReleasesCount.Text = count.ToString(Loc.Instance.Culture);
        ReleasesBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Plays the release in order.</summary>
    private async void Release_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ReleaseCard card || sender is not Button b) return;
        b.IsEnabled = false;
        try
        {
            var tracks = await _deezer.AlbumTracksAsync(card.Release.Album);
            if (tracks.Count > 0) _player.PlayList(tracks);
            else PlaylistMenu.Flash(b, Loc.T("artist.album_empty"));
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            PlaylistMenu.Flash(b, Loc.T("search.offline_title"));
        }
        finally { b.IsEnabled = true; }
    }

    private void ReleaseArtist_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // not a click on the card: the release is not played
        if ((sender as FrameworkElement)?.DataContext is ReleaseCard card) App.Current.ShowArtist(card.Release.Artist);
    }

    public sealed class ReleaseCard
    {
        public ReleaseCard(NewRelease release) => Release = release;
        public NewRelease Release { get; }
        public string Title => Release.Album.Title;
        public string Artist => Release.Artist;
        public string CoverUrl => Release.Album.CoverUrl;
        public string AccessibleName => $"{Title}, {Artist}";
        public bool IsThisWeek => DaysAgo(Release) <= 7;

        public static int DaysAgo(NewRelease r) => r.Album.Released is { } d ? Math.Max(0, (DateTime.Today - d.Date).Days) : int.MaxValue;

        /// <summary>"Single · 3 days ago".</summary>
        public string Subtitle
        {
            get
            {
                var kind = Release.Album.Kind switch
                {
                    "single" => Loc.T("artist.kind_single"),
                    "ep" => "EP",
                    "compile" => Loc.T("artist.kind_compilation"),
                    _ => Loc.T("artist.kind_album")
                };
                int days = DaysAgo(Release);
                var when = days switch
                {
                    0 => Loc.T("releases.today"),
                    1 => Loc.T("releases.yesterday"),
                    < 7 => Loc.F("releases.days_ago", days),
                    _ => Release.Album.Released?.ToString("d MMM", Loc.Instance.Culture) ?? ""
                };
                return string.Join(" · ", new[] { kind, when }.Where(s => s.Length > 0));
            }
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying))) return;
        foreach (var i in _items) i.SyncWith(_player);
    }

    // ===== Events =====

    private void Query_TextChanged(object sender, TextChangedEventArgs e)
    {
        ClearButton.Visibility = QueryBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _debounce.Stop();
        _debounce.Start();
    }

    private async void Query_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _debounce.Stop();
            e.Handled = true;
            await SearchAsync(QueryBox.Text, remember: true);
        }
        else if (e.Key == Key.Down && _items.Count > 0)
        {
            ResultList.SelectedIndex = 0;
            (ResultList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        QueryBox.Clear();
        QueryBox.Focus();
    }

    private async void Recent_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string q) return;
        QueryBox.Text = q;
        QueryBox.CaretIndex = q.Length;
        _debounce.Stop();
        await SearchAsync(q, remember: true);
    }

    /// <summary>A click on a row plays it in full, then the following results.</summary>
    private void ResultList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        for (var d = source; d != null && d != ResultList; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return;
        if (ItemsControl.ContainerFromElement(ResultList, source) is ListBoxItem { DataContext: TrackItem item })
            Play(item);
    }

    private void ResultList_KeyDown(object sender, KeyEventArgs e)
    {
        if (ResultList.SelectedItem is TrackItem item && e.Key is Key.Enter or Key.Space) { Play(item); e.Handled = true; }
    }

    private void Play(TrackItem item)
    {
        if (item.IsCurrent) { _player.TogglePlay(); return; }
        if (_lastQuery.Length > 0) Remember(_lastQuery);
        _player.PlayList(_items.Select(i => i.Track).ToList(), _items.IndexOf(item));
    }

    private void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrackItem item } b) PlaylistMenu.Open(b, item.Track);
    }

    private void Enqueue_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TrackItem item) _player.Enqueue(item.Track);
    }

    private async void Like_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not TrackItem item) return;
        bool like = !item.IsFavorite;
        item.IsFavorite = like;
        try
        {
            var saved = await _library.LikeAsync(item.Track, like);
            item.IsFavorite = saved.IsFavorite;
        }
        catch (Exception) { item.IsFavorite = !like; }
        if (sender is ToggleButton tb)
        {
            tb.IsChecked = item.IsFavorite;
            if (item.IsFavorite && !Shell.ReduceMotion) PlayerBar.Pop(tb);
        }
    }
}
