using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Library;
using Shazim.Core.Video;

namespace Shazim.App.Views;

/// <summary>The user's own playlists: create, rename, delete, play, shuffle, reorder, remove songs.</summary>
public partial class PlaylistsView : UserControl, IRefreshable
{
    private readonly PlaylistService _playlists;
    private readonly PlayerService _player;
    private readonly Core.Services.LibraryService _library;
    private readonly YouTubeVideoService _videos;
    private string? _selectedId;
    private List<Row> _rows = new();

    private sealed record Entry(string Id, string Name, string CountText, string ArtUrl, bool Pinned);

    /// <summary>A track row: its place in the playlist and the shared row model.</summary>
    private sealed record Row(int Index, TrackItem Item) { public string Number => (Index + 1).ToString(); }

    public PlaylistsView(IServiceProvider services)
    {
        _playlists = services.GetRequiredService<PlaylistService>();
        _player = services.GetRequiredService<PlayerService>();
        _library = services.GetRequiredService<Core.Services.LibraryService>();
        _videos = services.GetRequiredService<YouTubeVideoService>();
        InitializeComponent();
        _playlists.Changed += (_, _) => Dispatcher.BeginInvoke(Reload);
        _player.PropertyChanged += OnPlayerChanged;
    }

    public Task RefreshAsync()
    {
        Reload();
        return Task.CompletedTask;
    }

    /// <summary>Opens a given playlist (after it was created elsewhere).</summary>
    public void Select(string id)
    {
        _selectedId = id;
        Reload();
    }

    private void Reload()
    {
        var all = _playlists.All();
        EmptyAll.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Body.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var entries = all.Select(p => new Entry(p.Id, p.Name, Loc.F(p.Tracks.Count == 1 ? "playlist.count_one" : "playlist.count", p.Tracks.Count),
            p.Tracks.FirstOrDefault()?.AlbumArtUrl ?? "", p.Pinned)).ToList();
        PlaylistList.SelectionChanged -= Playlist_Selected;
        PlaylistList.ItemsSource = entries;
        if (all.Count == 0) { _selectedId = null; PlaylistList.SelectionChanged += Playlist_Selected; return; }
        var pick = entries.FirstOrDefault(e => e.Id == _selectedId) ?? entries[0];
        PlaylistList.SelectedItem = pick;
        PlaylistList.SelectionChanged += Playlist_Selected;
        ShowPlaylist(pick.Id);
    }

    private void ShowPlaylist(string id)
    {
        _selectedId = id;
        if (_playlists.Get(id) is not { } p) return;
        NameText.Text = p.Name;
        PinButton.Tag = TryFindResource(p.Pinned ? "IconPushPinFill" : "IconPushPin");
        PinButton.ToolTip = Loc.T(p.Pinned ? "pins.unpin_playlist" : "pins.pin_playlist");
        System.Windows.Automation.AutomationProperties.SetName(PinButton, (string)PinButton.ToolTip);
        var minutes = (int)Math.Round(p.TotalSeconds / 60);
        InfoText.Text = Loc.F(p.Tracks.Count == 1 ? "playlist.count_one" : "playlist.count", p.Tracks.Count) +
                        (minutes > 0 ? " · " + Loc.F("playlist.minutes", minutes) : "");
        HeaderArt.ImageSource = (TryFindResource("Artwork") as IValueConverter)?.Convert(p.Tracks.FirstOrDefault()?.AlbumArtUrl ?? "", typeof(ImageSource), "130",
            System.Globalization.CultureInfo.InvariantCulture) as ImageSource;
        _rows = p.Tracks.Select((t, i) => new Row(i, new TrackItem(t))).ToList();
        foreach (var r in _rows) r.Item.SyncWith(_player);
        TrackList.ItemsSource = _rows;
        bool empty = p.Tracks.Count == 0;
        EmptyOne.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TrackList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        PlayButton.IsEnabled = ShuffleButton.IsEnabled = YouTubeButton.IsEnabled = !empty;
        OrderButton.IsEnabled = p.Tracks.Count > 2;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying))) return;
        foreach (var r in _rows) r.Item.SyncWith(_player);
    }

    private void Playlist_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (PlaylistList.SelectedItem is Entry entry) ShowPlaylist(entry.Id);
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (NamePrompt.Ask(Window.GetWindow(this), Loc.T("playlist.new"), "") is { } name) Select(_playlists.Create(name).Id);
    }

    /// <summary>"From my Shazams": a playlist of the songs found tonight, today, this week or this month.</summary>
    private void Mix_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MixButton, Placement = PlacementMode.Bottom };
        foreach (var period in ShazamMix.Periods)
        {
            var item = new MenuItem { Header = Loc.T("mix.period_" + period) };
            item.Click += async (_, _) => await CreateMixAsync(period);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var moment = new MenuItem { Header = Loc.T("mix.period_moment"), ToolTip = Loc.T("mix.moment_tip") };
        moment.Click += async (_, _) => await CreateMixAsync("moment");
        menu.Items.Add(moment);
        var blend = new MenuItem { Header = Loc.T("blend.menu"), ToolTip = Loc.T("blend.tip") };
        blend.Click += async (_, _) => await CreateBlendAsync();
        menu.Items.Add(blend);
        menu.IsOpen = true;
    }

    /// <summary>Blend with a friend: their Shazim JSON export (Library > Export) mixed with this library.</summary>
    private async Task CreateBlendAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("blend.filter") + " (*.json)|*.json", Title = Loc.T("blend.menu") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        MixButton.IsEnabled = false;
        try
        {
            Core.Services.LibraryService.LibraryArchive archive;
            try { archive = await Core.Services.LibraryService.ReadExportAsync(dialog.FileName); }
            catch (Exception ex) when (ex is System.IO.IOException or System.Text.Json.JsonException or System.IO.InvalidDataException or UnauthorizedAccessException)
            {
                MessageBox.Show(Window.GetWindow(this), Loc.T("blend.bad_file"), Loc.T("blend.menu"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var counts = archive.Detections.GroupBy(d => d.TrackId).ToDictionary(g => g.Key, g => g.Count());
            foreach (var t in archive.Tracks) t.IsFavorite |= archive.FavoriteIds.Contains(t.Id);
            var result = Blend.Build(await _library.GetAllAsync(), archive.Tracks, counts);
            if (result.Tracks.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), Loc.T("blend.empty"), Loc.T("blend.menu"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var friend = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
            if (friend.Length > 30) friend = friend[..30];
            Select(_playlists.Create(Loc.F("blend.name", friend), result.Tracks).Id);
            MessageBox.Show(Window.GetWindow(this), Loc.F("blend.done", result.Tracks.Count, result.Common), Loc.T("blend.menu"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { MixButton.IsEnabled = true; }
    }

        private async Task CreateMixAsync(string period)
    {
        MixButton.IsEnabled = false;
        try
        {
            var now = DateTime.Now;
            var detections = await _library.GetHistoryAsync(5000);
            var tracks = (await _library.GetAllAsync()).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
            var songs = period == "moment" ? ShazamMix.ForMoment(detections, tracks, now) : ShazamMix.Build(detections, tracks, ShazamMix.Start(period, now));
            if (songs.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), Loc.T(period == "moment" ? "mix.moment_none" : "mix.none"), Loc.T("mix.button"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var name = period != "moment" ? Loc.F("mix.name_" + period, now.ToString("d MMM", Loc.Instance.Culture))
                : ShazamMix.IsWeekend(now) ? Loc.F("mix.moment_weekend", Loc.T("mix.moment_" + ShazamMix.PartOfDay(now)))
                : Loc.T("mix.moment_" + ShazamMix.PartOfDay(now));
            Select(_playlists.Create(name, songs).Id);
        }
        finally { MixButton.IsEnabled = true; }
    }

    /// <summary>
    /// Opens the playlist on YouTube, without an account: finds each song's video (cached, the same
    /// lookup the player uses), then opens a watch_videos link that YouTube plays as a temporary playlist.
    /// </summary>
    private async void YouTube_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId is not { } id || _playlists.Get(id) is not { } p || p.Tracks.Count == 0) return;
        YouTubeButton.IsEnabled = false;
        try
        {
            var ids = new List<string?>();
            int done = 0, missing = 0;
            foreach (var batch in p.Tracks.Chunk(4))
            {
                var found = await Task.WhenAll(batch.Select(async t =>
                {
                    try { return YouTubePlaylistLink.PickId(await _videos.FindAsync(t)); }
                    catch (Exception ex) when (ex is YouTubeLookupException or System.Net.Http.HttpRequestException or TaskCanceledException) { return null; }
                }));
                ids.AddRange(found);
                missing += found.Count(f => f == null);
                done += batch.Length;
                YouTubeText.Text = Loc.F("youtube_list.progress", done, p.Tracks.Count);
            }
            var links = YouTubePlaylistLink.Build(ids);
            var owner = Window.GetWindow(this);
            if (links.Count == 0)
            {
                MessageBox.Show(owner, Loc.T("youtube_list.none"), Loc.T("youtube_list.button"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var notes = new List<string>();
            if (missing > 0) notes.Add(Loc.F("youtube_list.missing", missing));
            if (links.Count > 1) notes.Add(Loc.F("youtube_list.parts", links.Count));
            if (notes.Count > 0 &&
                MessageBox.Show(owner, string.Join("\n\n", notes), Loc.T("youtube_list.button"), MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
                return;
            foreach (var link in links)
                try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); } catch { }
        }
        finally
        {
            YouTubeText.Text = Loc.T("youtube_list.button");
            YouTubeButton.IsEnabled = _playlists.Get(_selectedId ?? "")?.Tracks.Count > 0;
        }
    }

    /// <summary>Reorder by tempo: a smooth chain, or slow to fast. Tempos come from Deezer (cached), one song at a time.</summary>
    private void Order_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = OrderButton, Placement = PlacementMode.Bottom };
        foreach (var mode in new[] { "smooth", "rising" })
        {
            var item = new MenuItem { Header = Loc.T("order." + mode), ToolTip = Loc.T("order." + mode + "_tip") };
            item.Click += async (_, _) => await ReorderAsync(mode);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private async Task ReorderAsync(string mode)
    {
        if (_selectedId is not { } id || _playlists.Get(id) is not { } p || p.Tracks.Count < 3) return;
        var extras = App.Current.Services.GetRequiredService<Core.Services.TrackExtrasService>();
        OrderButton.IsEnabled = false;
        try
        {
            var bpm = new Dictionary<string, double?>();
            for (int i = 0; i < p.Tracks.Count; i++)
            {
                InfoText.Text = Loc.F("order.reading", i + 1, p.Tracks.Count);
                var t = p.Tracks[i];
                try { bpm[t.Id] = (await extras.GetAsync(t))?.Bpm; } catch (Exception) { bpm[t.Id] = null; }
            }
            int known = bpm.Values.Count(v => v is > 30);
            if (known < 2)
            {
                MessageBox.Show(Window.GetWindow(this), Loc.T("order.no_tempo"), Loc.T("order.button"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            double? Of(Core.Models.Track t) => bpm.TryGetValue(t.Id, out var v) ? v : null;
            var order = mode == "rising" ? PlaylistOrder.Rising(p.Tracks, Of) : PlaylistOrder.Smooth(p.Tracks, Of);
            _playlists.SetOrder(id, order);
            if (known < p.Tracks.Count)
                MessageBox.Show(Window.GetWindow(this), Loc.F("order.partial", p.Tracks.Count - known), Loc.T("order.button"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            OrderButton.IsEnabled = true;
            if (_selectedId == id) ShowPlaylist(id);
        }
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId is not { } id || _playlists.Get(id) is not { } p) return;
        _playlists.SetPinned(id, !p.Pinned);
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId is not { } id || _playlists.Get(id) is not { } p) return;
        if (NamePrompt.Ask(Window.GetWindow(this), Loc.T("playlist.rename"), p.Name) is { } name) _playlists.Rename(id, name);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId is not { } id || _playlists.Get(id) is not { } p) return;
        var answer = MessageBox.Show(Window.GetWindow(this), Loc.F("playlist.delete_confirm", p.Name), Loc.T("playlist.delete"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        _selectedId = null;
        _playlists.Delete(id);
    }

    private void Play_Click(object sender, RoutedEventArgs e) => PlayFrom(0);

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count > 0) _player.ShuffleAll(_rows.Select(r => r.Item.Track).ToList());
    }

    private void PlayFrom(int index)
    {
        if (_rows.Count == 0) return;
        var row = _rows[Math.Clamp(index, 0, _rows.Count - 1)];
        if (row.Item.IsCurrent) { _player.TogglePlay(); return; }
        _player.PlayList(_rows.Select(r => r.Item.Track).ToList(), row.Index);
    }

    private void TrackList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        for (var d = source; d != null && d != TrackList; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return;
        if (ItemsControl.ContainerFromElement(TrackList, source) is ListBoxItem { DataContext: Row row }) PlayFrom(row.Index);
    }

    private void TrackList_KeyDown(object sender, KeyEventArgs e)
    {
        if (TrackList.SelectedItem is not Row row || _selectedId is not { } id) return;
        if (e.Key is Key.Enter or Key.Space) { PlayFrom(row.Index); e.Handled = true; }
        else if (e.Key == Key.Delete) { _playlists.RemoveAt(id, row.Index); e.Handled = true; }
    }

    private Row? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as Row;

    private void Up_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r && _selectedId is { } id) _playlists.Move(id, r.Index, -1); }
    private void Down_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r && _selectedId is { } id) _playlists.Move(id, r.Index, +1); }
    private void Remove_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r && _selectedId is { } id) _playlists.RemoveAt(id, r.Index); }
}
