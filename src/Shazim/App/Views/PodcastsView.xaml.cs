using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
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
using Shazim.Core.Podcasts;

namespace Shazim.App.Views;

/// <summary>
/// Podcasts: those followed, episodes in progress or downloaded, Apple's charts by genre, search; and the page of
/// one podcast with its episodes.
/// </summary>
public partial class PodcastsView : UserControl, IRefreshable, IDisposable
{
    private const double BarWidth = 220;
    private readonly PodcastService _podcasts;
    private readonly PlayerService _player;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, RadioButton> _filters = new();
    private CancellationTokenSource? _listCts, _showCts;
    private List<EpisodeRow> _rows = new();     // of the page shown
    private List<EpisodeRow> _mine = new();     // in progress, downloaded
    private string _filter = "top";
    private PodcastShow? _show;
    private bool _loaded;

    public sealed record ShowCard(PodcastShow Show, bool HasNew);

    public sealed class EpisodeRow : ObservableObject
    {
        private readonly PodcastService _podcasts;
        private readonly bool _naming;
        private EpisodeState? _state;
        private bool _isCurrent, _isPlaying;

        /// <param name="naming">The row stands among other podcasts' episodes: it says whose it is.</param>
        public EpisodeRow(PodcastService podcasts, PodcastShow show, PodcastEpisode episode, EpisodeState? state, bool naming)
        {
            _podcasts = podcasts; Show = show; Episode = episode; _state = state; _naming = naming;
        }

        public PodcastShow Show { get; }
        public PodcastEpisode Episode { get; }
        public string Title => Episode.Title.Length > 0 ? Episode.Title : Show.Title;
        public string Art => Episode.ArtworkUrl.StartsWith("https://", StringComparison.Ordinal) ? Episode.ArtworkUrl : Show.ArtworkUrl;
        public string Summary => Episode.Description.Split('\n', 2)[0];
        public bool IsDone => _state?.Done == true;
        public bool InProgress => _state?.InProgress == true;
        private double Length => _state?.Duration > 0 ? _state.Duration : Episode.DurationSeconds;
        public double ProgressWidth => InProgress && Length > 0 ? BarWidth * Math.Clamp(_state!.Position / Length, 0, 1) : 0;

        public string Detail
        {
            get
            {
                var parts = new List<string>();
                if (_naming) parts.Add(Show.Title);
                if (Episode.PublishedUtc > DateTime.MinValue) parts.Add(Day(Episode.PublishedUtc.ToLocalTime()));
                if (InProgress && Length > 0) parts.Add(Loc.F("podcast.left", Minutes(Length - _state!.Position)));
                else if (Length > 0) parts.Add(Minutes(Length));
                return string.Join(" · ", parts);
            }
        }

        private static string Day(DateTime d)
        {
            var culture = Loc.Instance.Culture;
            return d.Date == DateTime.Today ? Loc.T("podcast.today") : d.Date == DateTime.Today.AddDays(-1) ? Loc.T("podcast.yesterday")
                : d.ToString(d.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy", culture);
        }

        private static string Minutes(double seconds)
        {
            int m = Math.Max(1, (int)Math.Round(seconds / 60));
            return m < 60 ? Loc.F("unit.minutes", m) : Loc.F("sleep.hours_minutes", m / 60, m % 60);
        }

        private double? Downloading => _podcasts.DownloadProgress(Episode.Id);
        private bool HasFile => _podcasts.FileOf(_state) != null;
        public string DownloadText => Downloading is { } p ? p.ToString("P0", Loc.Instance.Culture) : "";
        public Geometry? DownloadIcon => IconView.Get(Downloading != null ? "IconX" : HasFile ? "IconTrash" : "IconDownload");
        public string DownloadTip => Loc.T(Downloading != null ? "podcast.download_cancel" : HasFile ? "podcast.download_delete" : "podcast.download");
        public string DoneTip => Loc.T(IsDone ? "podcast.undone" : "podcast.done");

        public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
        public bool IsPlaying { get => _isPlaying; set => Set(ref _isPlaying, value); }

        public void Refresh()
        {
            _state = _podcasts.Find(Episode.Id);
            OnPropertyChanged(string.Empty); // every property
        }
    }

    public PodcastsView(IServiceProvider services)
    {
        _podcasts = services.GetRequiredService<PodcastService>();
        _player = services.GetRequiredService<PlayerService>();
        InitializeComponent();
        BuildFilters();
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await LoadAsync(); };
        _podcasts.ShowsChanged += OnShowsChanged;
        _podcasts.EpisodeChanged += OnEpisodeChanged;
        _player.PropertyChanged += OnPlayerChanged;
    }

    public void Dispose()
    {
        _podcasts.ShowsChanged -= OnShowsChanged;
        _podcasts.EpisodeChanged -= OnEpisodeChanged;
        _player.PropertyChanged -= OnPlayerChanged;
        _listCts?.Cancel();
        _showCts?.Cancel();
    }

    public async Task RefreshAsync()
    {
        if (!_loaded)
        {
            _loaded = true;
            if (_podcasts.Followed().Count > 0) { _filters["mine"].IsChecked = true; return; } // loads
        }
        else if (_filter is not ("mine" or "progress" or "downloads")) return;
        await LoadAsync();
    }

    /// <summary>The country of the charts: the one of Windows, else France.</summary>
    private static string Country => RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } c && c.All(char.IsAsciiLetterUpper) ? c : "FR";

    private void BuildFilters()
    {
        var keys = new[] { "mine", "progress", "downloads", "top" }.Select(k => (k, Loc.T("podcast.filter_" + k)))
            .Concat(PodcastService.Genres.Select(g => ("genre:" + g.Id, Loc.T("podcast.genre_" + g.Key))));
        foreach (var (key, label) in keys)
        {
            var b = new RadioButton
            {
                Style = (Style)FindResource("SegmentItem"), GroupName = "podcastfilter", Content = label,
                Margin = new Thickness(0, 0, 6, 6), Height = 34, IsChecked = key == _filter,
            };
            b.Checked += async (_, _) =>
            {
                _filter = key;
                if (QueryBox.Text.Length > 0) QueryBox.Text = ""; // loads too
                else await LoadAsync();
            };
            _filters[key] = b;
            FilterBar.Children.Add(b);
        }
    }

    private void Query_TextChanged(object sender, TextChangedEventArgs e) { _debounce.Stop(); _debounce.Start(); }

    // ===== The list =====

    private async Task LoadAsync()
    {
        _listCts?.Cancel();
        var cts = _listCts = new CancellationTokenSource();
        var query = QueryBox.Text.Trim();
        ExportButton.IsEnabled = _podcasts.Followed().Count > 0;
        if (query.Length < 2 && _filter is "progress" or "downloads")
        {
            var states = _filter == "progress" ? _podcasts.InProgress() : _podcasts.Downloaded();
            _mine = states.Select(s => new EpisodeRow(_podcasts, s.Show, s.Episode, s, naming: true)).ToList();
            MarkCurrent();
            MineList.ItemsSource = _mine;
            Show(MineList);
            if (_mine.Count == 0) ShowStatus($"podcast.no_{_filter}_title", $"podcast.no_{_filter}_text", "podcast.see_top");
            return;
        }
        if (query.Length < 2 && _filter == "mine")
        {
            // New episodes first, then the last ones to have published.
            var cards = _podcasts.Followed().OrderByDescending(s => s.HasNew).ThenByDescending(s => s.LatestUtc).Select(s => new ShowCard(s, s.HasNew)).ToList();
            ShowList.ItemsSource = cards;
            Show(ShowList);
            if (cards.Count == 0) ShowStatus("podcast.no_mine_title", "podcast.no_mine_text", "podcast.see_top");
            return;
        }
        ShowStatus("podcast.loading", null, null);
        try
        {
            var found = query.Length >= 2 ? await _podcasts.SearchAsync(query, Country, cts.Token)
                : await _podcasts.TopAsync(Country, _filter.StartsWith("genre:", StringComparison.Ordinal) ? int.Parse(_filter[6..], CultureInfo.InvariantCulture) : 0, cts.Token);
            if (cts.IsCancellationRequested) return;
            ShowList.ItemsSource = found.Select(s => new ShowCard(s, false)).ToList();
            Show(ShowList);
            if (found.Count == 0) ShowStatus("podcast.none_title", "podcast.none_text", null);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException)
        {
            if (!cts.IsCancellationRequested) ShowStatus("search.offline_title", "podcast.offline", "radio.map_retry");
        }
    }

    private void Show(UIElement? list)
    {
        ShowList.Visibility = list == ShowList ? Visibility.Visible : Visibility.Collapsed;
        MineList.Visibility = list == MineList ? Visibility.Visible : Visibility.Collapsed;
        StatusPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowStatus(string title, string? text, string? button)
    {
        Show(null);
        StatusTitle.Text = Loc.T(title);
        StatusText.Text = text == null ? "" : Loc.T(text);
        StatusButton.Tag = button;
        StatusButton.Content = button == null ? null : Loc.T(button);
        StatusButton.Visibility = button == null ? Visibility.Collapsed : Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
    }

    private async void Status_Click(object sender, RoutedEventArgs e)
    {
        if ((string?)StatusButton.Tag == "podcast.see_top") _filters["top"].IsChecked = true;
        else await LoadAsync();
    }

    // ===== One podcast =====

    public async void Open(PodcastShow show)
    {
        _show = show;
        ListPanel.Visibility = Visibility.Collapsed;
        ShowPanel.Visibility = Visibility.Visible;
        _rows = new();
        EpisodeList.ItemsSource = _rows;
        FillHeader(show);
        _podcasts.MarkSeen(show);
        await LoadEpisodesAsync(show);
    }

    private async Task LoadEpisodesAsync(PodcastShow show)
    {
        _showCts?.Cancel();
        var cts = _showCts = new CancellationTokenSource();
        EpisodeStatusText.Text = Loc.T("podcast.loading_episodes");
        RetryButton.Visibility = Visibility.Collapsed;
        EpisodeStatus.Visibility = Visibility.Visible;
        try
        {
            var episodes = await _podcasts.EpisodesAsync(show, cts.Token);
            if (cts.IsCancellationRequested) return;
            var states = _podcasts.States();
            _rows = episodes.Select(e => new EpisodeRow(_podcasts, show, e, states.GetValueOrDefault(e.Id), naming: false)).ToList();
            MarkCurrent();
            FillHeader(show); // the feed brought the author, the picture, the description
            EpisodeList.ItemsSource = _rows;
            if (_rows.Count > 0) { EpisodeList.ScrollIntoView(_rows[0]); EpisodeStatus.Visibility = Visibility.Collapsed; }
            else EpisodeStatusText.Text = Loc.T("podcast.no_episodes");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException or System.Xml.XmlException)
        {
            if (cts.IsCancellationRequested) return;
            EpisodeStatusText.Text = Loc.T(ex is PodcastWithoutFeedException ? "podcast.no_feed" : "podcast.feed_failed");
            RetryButton.Visibility = ex is PodcastWithoutFeedException ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void FillHeader(PodcastShow show)
    {
        ShowTitle.Text = show.Title;
        ShowMeta.Text = string.Join(" · ", new[] { show.Author, show.Genre, _rows.Count > 0 ? Loc.F("podcast.count", _rows.Count.ToString("N0", Loc.Instance.Culture)) : "" }.Where(s => s.Length > 0));
        ShowText.Text = show.Description.Replace('\n', ' ');
        ShowText.ToolTip = show.Description.Length > 0 ? new ToolTip { Content = new TextBlock { Text = show.Description, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 } } : null;
        ShowText.Visibility = show.Description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowArt.ImageSource = (ImageSource?)new ArtworkConverter().Convert(show.ArtworkUrl, typeof(ImageSource), "150", CultureInfo.InvariantCulture);
        UpdateFollow();
    }

    private void UpdateFollow()
    {
        if (_show == null) return;
        bool followed = _podcasts.IsFollowed(_show);
        FollowButton.Content = Loc.T(followed ? "podcast.followed" : "podcast.follow");
        FollowButton.ToolTip = Loc.T(followed ? "podcast.unfollow" : "podcast.follow_tip");
        FollowButton.Style = (Style)FindResource(followed ? "SecondaryButton" : "PrimaryButton");
    }

    private void Follow_Click(object sender, RoutedEventArgs e) { if (_show != null) _podcasts.SetFollowed(_show, !_podcasts.IsFollowed(_show)); }
    private async void Retry_Click(object sender, RoutedEventArgs e) { if (_show != null) await LoadEpisodesAsync(_show); }

    private async void Back_Click(object sender, RoutedEventArgs e)
    {
        _showCts?.Cancel();
        _show = null;
        ShowPanel.Visibility = Visibility.Collapsed;
        ListPanel.Visibility = Visibility.Visible;
        if (_filter is "mine" or "progress" or "downloads" || ShowList.ItemsSource == null) await LoadAsync();
    }

    // ===== Changes from elsewhere =====

    private void OnShowsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        UpdateFollow();
        if (_loaded && _show == null && _filter == "mine" && QueryBox.Text.Trim().Length < 2) _ = LoadAsync();
    });

    private void OnEpisodeChanged(string id) => Dispatcher.BeginInvoke(() =>
    {
        foreach (var r in _rows.Concat(_mine)) if (r.Episode.Id == id) r.Refresh();
    });

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying)) MarkCurrent();
    }

    private void MarkCurrent()
    {
        var id = _player.Current?.Id;
        foreach (var r in _rows.Concat(_mine))
        {
            r.IsCurrent = r.Episode.Id == id;
            r.IsPlaying = r.IsCurrent && _player.IsPlaying;
        }
    }

    // ===== Clicks =====

    /// <summary>What was clicked in a list, unless it was one of the row's own buttons.</summary>
    private static T? Clicked<T>(object list, RoutedEventArgs e) where T : class
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual && d != list; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ButtonBase or ScrollBar) return null;
            if (d is ListBoxItem item) return item.DataContext as T;
        }
        return null;
    }

    private void ShowList_Click(object sender, MouseButtonEventArgs e) { if (Clicked<ShowCard>(sender, e) is { } c) Open(c.Show); }
    private void ShowList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space) || ShowList.SelectedItem is not ShowCard c) return;
        e.Handled = true;
        Open(c.Show);
    }

    private void EpisodeList_Click(object sender, MouseButtonEventArgs e) { if (Clicked<EpisodeRow>(sender, e) is { } r) Play(r); }
    private void EpisodeList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space) || e.OriginalSource is ButtonBase || ((ListBox)sender).SelectedItem is not EpisodeRow r) return;
        e.Handled = true;
        Play(r);
    }

    private void Play(EpisodeRow r)
    {
        if (r.IsCurrent) _player.TogglePlay();
        else _player.PlayEpisode(r.Show, r.Episode);
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not EpisodeRow r) return;
        _podcasts.Remember(r.Show, r.Episode);
        _podcasts.SetDone(r.Episode.Id, !r.IsDone);
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is EpisodeRow r) await DownloadAsync(r);
    }

    private async Task DownloadAsync(EpisodeRow r)
    {
        if (await ToggleDownloadAsync(_podcasts, r) is { } error) Tell(error);
        else if (_filter == "downloads" && _show == null) await LoadAsync();
    }

    /// <summary>Downloads the episode, cancels its download or deletes its file. Returns the text key of what went wrong.</summary>
    internal static async Task<string?> ToggleDownloadAsync(PodcastService podcasts, EpisodeRow r)
    {
        var id = r.Episode.Id;
        if (podcasts.DownloadProgress(id) != null) { podcasts.CancelDownload(id); return null; }
        if (podcasts.FileOf(podcasts.Find(id)) != null) return podcasts.DeleteDownload(id) ? null : "podcast.delete_failed";
        try { await podcasts.DownloadAsync(r.Show, r.Episode); return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException) { return "podcast.download_failed"; }
    }

    private void Tell(string key, MessageBoxImage image = MessageBoxImage.Warning, params object[] args)
    {
        var text = args.Length > 0 ? Loc.F(key, args) : Loc.T(key);
        if (Window.GetWindow(this) is { } w) MessageBox.Show(w, text, Loc.T("mainwin.podcasts"), MessageBoxButton.OK, image);
    }

    // ===== To and from another app or the phone =====

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = Loc.T("podcast.export_tip"), FileName = "podcasts", Filter = "OPML|*.opml", DefaultExt = ".opml", AddExtension = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllText(dialog.FileName, _podcasts.ExportOpml()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Tell("lib.export_failed", args: ex.Message); }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Loc.T("podcast.import_tip"), Filter = "OPML|*.opml;*.xml" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 20_000_000) throw new IOException(Loc.T("podcast.import_bad"));
            int added = _podcasts.ImportOpml(await File.ReadAllTextAsync(dialog.FileName));
            _filters["mine"].IsChecked = true;
            Tell("podcast.imported", MessageBoxImage.Information, added);
            await _podcasts.CheckNewAsync(); // brings their pictures
        }
        catch (System.Xml.XmlException) { Tell("podcast.import_bad"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Tell("lib.import_failed", args: ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { } // offline: later
    }

    /// <summary>Dev tool: "podcast search x", "podcast filter genre:1489", "podcast open 0", "podcast play 0"…</summary>
    internal async Task DevAsync(string command)
    {
        var a = command.Split(' ', 2);
        int n = a.Length > 1 && int.TryParse(a[1], out var i) ? i : 0;
        var rows = _show != null ? _rows : _mine;
        switch (a[0])
        {
            case "search": QueryBox.Text = a.Length > 1 ? a[1] : ""; break;
            case "filter": _filters[a[1]].IsChecked = true; break;
            case "open": Open(((List<ShowCard>)ShowList.ItemsSource)[n].Show); break;
            case "back": Back_Click(this, new RoutedEventArgs()); break;
            case "follow": Follow_Click(this, new RoutedEventArgs()); break;
            case "play": Play(rows[n]); break;
            case "download": await DownloadAsync(rows[n]); break;
        }
    }
}
