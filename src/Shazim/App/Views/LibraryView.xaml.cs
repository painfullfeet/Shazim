using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Services;

namespace Shazim.App.Views;

/// <summary>Every track ever Shazimed: search, filter, sort, preview, open the sheet.</summary>
public partial class LibraryView : UserControl, IRefreshable
{
    private readonly LibraryService _library;
    private readonly PlayerService _player;
    private readonly Core.Library.PinService _pins;
    private readonly DispatcherTimer _searchDebounce;
    private List<TrackItem> _items = new();
    private bool _dirty = true;
    private int _loadVersion;

    public LibraryView(IServiceProvider services)
    {
        _library = services.GetRequiredService<LibraryService>();
        _player = services.GetRequiredService<PlayerService>();
        _pins = services.GetRequiredService<Core.Library.PinService>();
        InitializeComponent();

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchDebounce.Tick += async (_, _) => { _searchDebounce.Stop(); await LoadAsync(); };

        _library.Changed += (_, _) => Dispatcher.BeginInvoke(async () =>
        {
            _dirty = true;
            if (IsVisible) await LoadAsync();
        });
        _player.PropertyChanged += OnPlayerChanged;
    }

    public Task RefreshAsync() => _dirty ? LoadAsync() : Task.CompletedTask;

    private LibrarySort CurrentSort =>
        (SortCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<LibrarySort>(tag, out var s) ? s : LibrarySort.Recent;

    private bool FavoritesOnly => FilterFav.IsChecked == true;

    private async Task LoadAsync()
    {
        int version = ++_loadVersion;
        var query = SearchBox.Text;
        var tracks = await _library.SearchAsync(query, CurrentSort);
        if (FavoritesOnly) tracks = tracks.Where(t => t.IsFavorite).ToList();
        else if (FilterShazimed.IsChecked == true) tracks = tracks.Where(t => t.DetectionCount > 0).ToList();
        else if (FilterLiked.IsChecked == true) tracks = tracks.Where(t => t.DetectionCount == 0).ToList(); // added by hand: the other half of "Shazimed"
        // Apps the songs were heard in: fill the filter, and keep only that app's songs when one is picked.
        var detections = await _library.GetHistoryAsync(20000);
        if (version != _loadVersion) return;
        FillApps(detections);
        if (SelectedApp is { } app)
        {
            var ids = Core.Services.SourceApps.TracksIn(detections, app);
            tracks = tracks.Where(t => ids.Contains(t.Id)).ToList();
        }
        if (version != _loadVersion) return; // a newer load started meanwhile

        // Pinned songs stay on top (newest pin first), whatever the sort.
        var pinned = _pins.Pinned();
        tracks = Core.Library.PinService.PinnedFirst(tracks, t => t.Id, pinned);
        _items = tracks.Select(t => new TrackItem(t) { IsPinned = pinned.Contains(t.Id) }).ToList();
        foreach (var i in _items) i.SyncWith(_player);
        PlayAllPanel.Visibility = _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TrackList.ItemsSource = _items;
        _dirty = false;

        int total = await _library.GetTrackCountAsync();
        int plays = await _library.GetDetectionCountAsync();
        CountText.Text = total switch
        {
            0 => "",
            1 => Loc.F("lib.count_one", Formats.Times(plays)),
            _ => Loc.F("lib.count_many", total, plays)
        };
        UpdateEmptyState(tracks.Count, total, query);
    }

    private bool _fillingApps;

    private string? SelectedApp => AppCombo.SelectedItem is ComboBoxItem { Tag: string app } && app.Length > 0 ? app : null;

    /// <summary>"All apps", then each app with its number of Shazams; hidden until an app is known.</summary>
    private void FillApps(List<Core.Models.Detection> detections)
    {
        var apps = Core.Services.SourceApps.Count(detections);
        var keep = SelectedApp;
        _fillingApps = true;
        try
        {
            AppCombo.Items.Clear();
            AppCombo.Items.Add(new ComboBoxItem { Content = Loc.T("library.all_apps"), Tag = "" });
            foreach (var (name, count) in apps)
                AppCombo.Items.Add(new ComboBoxItem { Content = $"{name} ({count})", Tag = name });
            AppCombo.SelectedItem = AppCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (keep ?? "")) ?? AppCombo.Items[0];
        }
        finally { _fillingApps = false; }
        AppCombo.Visibility = apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void App_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingApps || !IsLoaded) return;
        await LoadAsync();
    }

    private void UpdateEmptyState(int shown, int total, string query)
    {
        bool empty = shown == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TrackList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Visibility = total == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!empty) return;

        EmptyAction.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(query))
        {
            EmptyIcon.Data = IconView.Get("IconMagnifyingGlass");
            EmptyTitle.Text = Loc.T("home.no_result");
            EmptyText.Text = Loc.F("lib.no_match", query.Trim());
        }
        else if (FavoritesOnly)
        {
            EmptyIcon.Data = IconView.Get("IconHeart");
            EmptyTitle.Text = Loc.T("lib.no_fav_title");
            EmptyText.Text = Loc.T("lib.no_fav_text");
        }
        else if (FilterLiked.IsChecked == true || FilterShazimed.IsChecked == true)
        {
            EmptyIcon.Data = IconView.Get(FilterLiked.IsChecked == true ? "IconMagnifyingGlass" : "IconWaveform");
            EmptyTitle.Text = Loc.T("lib.no_filter_title");
            EmptyText.Text = Loc.T(FilterLiked.IsChecked == true ? "lib.no_liked_text" : "lib.no_shazimed_text");
        }
        else
        {
            EmptyIcon.Data = IconView.Get("IconMusicNotes");
            EmptyTitle.Text = Loc.T("lib.empty_title");
            EmptyText.Text = Loc.T("lib.empty_text");
            EmptyAction.Visibility = Visibility.Visible;
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PlayerService.IsPlaying) or nameof(PlayerService.Current))) return;
        foreach (var item in _items) item.SyncWith(_player);
    }

    private void PlayAll_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0) return;
        _player.Shuffle = false;
        _player.PlayList(_items.Select(i => i.Track).ToList());
    }

    private void ShuffleAll_Click(object sender, RoutedEventArgs e) => _player.ShuffleAll(_items.Select(i => i.Track).ToList());

    /// <summary>Plays the row in full, then the rest of the list as shown.</summary>
    private void PlayFrom(TrackItem item)
    {
        if (item.IsCurrent) { _player.TogglePlay(); return; }
        _player.PlayList(_items.Select(i => i.Track).ToList(), _items.IndexOf(item));
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private async void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) await LoadAsync();
    }

    private async void Sort_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await LoadAsync();
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.Tag is TrackItem item) PlayFrom(item);
    }

    /// <summary>"Open in": the song's platforms (their apps when installed: Spotify, Deezer, Apple Music or Cider).</summary>
    private void OpenIn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TrackItem item } b) return;
        var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var links = item.Track.Platforms.ToList();
        foreach (var l in links)
        {
            var app = l.Platform switch
            {
                "Spotify" when Shell.HasHandler("spotify") => "Spotify",
                "Deezer" when Shell.HasHandler("deezer") => "Deezer",
                "Apple Music" when Shell.HasAppleMusic => "Apple Music",
                _ => null
            };
            var mi = new MenuItem { Header = app != null && app != l.Platform ? $"{l.Platform} ({app})" : l.Platform };
            if (BrandIcons.For(l.Platform) is { } logo)
                mi.Icon = new IconView { Data = logo, Width = 14, Height = 14, Foreground = new SolidColorBrush(PlatformColors.For(l.Platform)) };
            var url = l.Url;
            mi.Click += (_, _) => Shell.OpenPlatform(url);
            menu.Items.Add(mi);
        }
        if (Shell.HasCider)
        {
            var cider = new MenuItem { Header = "Cider" };
            var t = item.Track;
            cider.Click += (_, _) => { if (Shell.OpenInCider(t)) PlaylistMenu.Flash(b, Loc.T("detail.cider_copied")); };
            menu.Items.Add(cider);
        }
        var yt = new MenuItem { Header = Loc.T("detail.search_youtube") };
        var q = Uri.EscapeDataString($"{item.Track.Artist} {item.Track.Title}");
        yt.Click += (_, _) => Shell.Open("https://www.youtube.com/results?search_query=" + q);
        menu.Items.Add(yt);
        menu.IsOpen = true;
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TrackItem item } b) return;
        if (Services.MusicDownloadService.Existing(item.Track) is { } done)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + done + "\""); } catch { }
            return;
        }
        PlaylistMenu.Flash(b, Loc.T("detail.downloading"));
        var file = await App.Current.Services.GetRequiredService<Services.MusicDownloadService>().SaveAsync(item.Track);
        PlaylistMenu.Flash(b, file != null ? Loc.T("detail.downloaded") : Loc.T("detail.download_failed"));
        item.RefreshBadges();
    }

    private async void Pin_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not TrackItem item) return;
        item.IsPinned = _pins.Toggle(item.Track.Id);
        await LoadAsync();
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not TrackItem item) return;
        item.IsFavorite = await _library.ToggleFavoriteAsync(item.Track.Id);
        if (sender is ToggleButton tb) tb.IsChecked = item.IsFavorite;
    }

    /// <summary>A click on a row (not on its buttons) opens the track sheet.</summary>
    private void TrackList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        for (var d = source; d != null && d != TrackList; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return;
        if (ItemsControl.ContainerFromElement(TrackList, source) is ListBoxItem { DataContext: TrackItem item })
            Open(item);
    }

    private void TrackList_KeyDown(object sender, KeyEventArgs e)
    {
        if (TrackList.SelectedItem is not TrackItem item) return;
        if (e.Key == Key.Enter) { Open(item); e.Handled = true; }
        else if (e.Key == Key.Space) { PlayFrom(item); e.Handled = true; }
    }

    private void Open(TrackItem item) => (Window.GetWindow(this) as MainWindow)?.ShowTrack(item.Track);

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = Loc.T("lib.export_title"),
            FileName = $"bibliotheque-shazim-{DateTime.Now:yyyy-MM-dd}",
            Filter = Loc.T("lib.export_filter"),
            DefaultExt = ".csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            await _library.ExportAsync(dialog.FileName);
            CountText.Text = Loc.F("lib.exported", System.IO.Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this)!, Loc.F("lib.export_failed", ex.Message), Loc.T("lib.export_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Merges a library into this one: a full JSON export (from another PC) or one of the automatic
    /// backups (backups\shazim-*.db). Nothing already here is replaced or deleted.
    /// </summary>
    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("lib.import_title"),
            Filter = Loc.T("lib.import_filter"),
            InitialDirectory = LibraryBackups.Folder
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        ImportButton.IsEnabled = false;
        try
        {
            var archive = await LibraryBackups.ReadAsync(dialog.FileName);
            var result = await _library.ImportAsync(archive);
            // A message box: the count line is refreshed by the library change right after.
            MessageBox.Show(Window.GetWindow(this)!, Loc.F("lib.imported", result.TracksAdded, result.DetectionsAdded, result.FavoritesAdded),
                Loc.T("lib.import_title"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this)!, Loc.F("lib.import_failed", ex.Message), Loc.T("lib.import_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { ImportButton.IsEnabled = true; }
    }

    private void EmptyAction_Click(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.Navigate("home");
}
