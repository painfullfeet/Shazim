using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.Core.Models;
using Shazim.Core.Services;

namespace Shazim.App.Views;

/// <summary>Statistics: totals, the last 30 days, highlights, top artists and genres, sources.</summary>
public partial class StatsView : UserControl, IRefreshable
{
    private readonly LibraryService _library;
    private readonly ArtworkConverter _art = new();
    private bool _dirty = true;

    public StatsView(IServiceProvider services)
    {
        _library = services.GetRequiredService<LibraryService>();
        _listens = services.GetRequiredService<Core.Player.ListeningLog>();
        _cache = services.GetRequiredService<Core.Video.AudioCacheService>();
        InitializeComponent();
        _library.Changed += (_, _) => _dirty = true;
        _listens.Changed += (_, _) => _dirty = true;
        _cache.Changed += (_, _) => _dirty = true;
        Loaded += (_, _) => RecapButtonText.Text = Loc.F("recap.button_year", RecapYear);
    }

    private readonly Core.Player.ListeningLog _listens;
    private readonly Core.Video.AudioCacheService _cache;

    public async Task RefreshAsync()
    {
        if (!_dirty) return;
        _dirty = false;
        var stats = await _library.GetStatsAsync(DateTime.Now);
        var listening = await Task.Run(() => _listens.Summarize(DateTime.Now));
        Show(stats, listening);
    }

    /// <summary>"3 h 25 min", "42 min", "50 s".</summary>
    private static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        if (t.TotalMinutes >= 1) return $"{(int)t.TotalMinutes} min";
        return $"{(int)t.TotalSeconds} s";
    }

    private void ShowListening(Core.Player.ListeningStats l)
    {
        var culture = Loc.Instance.Culture;
        ListenSection.Visibility = l.IsEmpty && _cache.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ListenTotal.Text = Duration(l.TotalSeconds);
        ListenWeek.Text = Duration(l.WeekSeconds);
        ListenTracks.Text = l.DistinctTracks.ToString("N0", culture);
        CacheValue.Text = _cache.Count.ToString("N0", culture);
        CacheLabel.Text = Loc.F("stats.cached", Math.Round(_cache.TotalBytes / (1024.0 * 1024)));

        double max = Math.Max(1, l.LastDays.Count > 0 ? l.LastDays.Max(d => d.Minutes) : 1);
        ListenChart.ItemsSource = l.LastDays.Select(d => new
        {
            BarHeight = d.Minutes <= 0 ? 2 : 4 + 76.0 * d.Minutes / max,
            BarOpacity = d.Minutes <= 0 ? 0.25 : d.Day == DateTime.Today ? 1.0 : 0.75,
            Tip = $"{d.Day.ToString("ddd d MMM", culture)} : {Duration(d.Minutes * 60)}"
        }).ToList();
        ListenDaysTotal.Text = Duration(l.LastDays.Sum(d => d.Minutes) * 60);

        object[] Ranked(IReadOnlyList<Core.Player.ListenRank> items, bool numbered)
        {
            if (items.Count == 0) return new[] { Row(0, Loc.T("stats.listen_none"), 0, 1, "", 150) };
            double top = Math.Max(1, items.Max(i => i.Seconds));
            return items.Select((x, i) => Row(numbered ? i + 1 : 0, x.Detail.Length > 0 ? $"{x.Name} · {x.Detail}" : x.Name,
                (int)Math.Round(x.Seconds), (int)Math.Round(top), Duration(x.Seconds), 150)).ToArray();
        }
        ListenTopTracks.ItemsSource = Ranked(l.TopTracks, true);
        ListenTopArtists.ItemsSource = Ranked(l.TopArtists, true);
        ListenSources.ItemsSource = Ranked(l.Sources, false);
    }

    private void Show(LibraryStats s, Core.Player.ListeningStats listening)
    {
        var culture = Loc.Instance.Culture;
        bool empty = s.IsEmpty && listening.IsEmpty;
        EmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        StatsBody.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty) return;
        ShowListening(listening);
        if (s.IsEmpty) return;

        TracksValue.Text = s.TrackCount.ToString("N0", culture);
        PlaysValue.Text = s.PlayCount.ToString("N0", culture);
        MonthValue.Text = s.PlaysThisMonth.ToString("N0", culture);
        FavValue.Text = s.FavoriteCount.ToString("N0", culture);

        // Bar chart of the last days.
        int max = Math.Max(1, s.LastDays.Max(d => d.Count));
        DaysChart.ItemsSource = s.LastDays.Select(d => new
        {
            BarHeight = d.Count == 0 ? 2 : 6 + 114.0 * d.Count / max,
            BarOpacity = d.Count == 0 ? 0.25 : d.Day == DateTime.Today ? 1.0 : 0.75,
            Tip = $"{d.Day.ToString("ddd d MMM", culture)} : {Formats.Times(d.Count)}"
        }).ToList();
        DaysStart.Text = s.LastDays.Count > 0 ? s.LastDays[0].Day.ToString("d MMM", culture) : "";
        DaysTotal.Text = Loc.F("stats.days_total", s.LastDays.Sum(d => d.Count));

        // Highlights.
        Highlights.Children.Clear();
        if (s.TrackOfTheMonth is { } month)
            Highlights.Children.Add(Highlight(Loc.T("stats.track_of_month"), month.Track, Loc.F("fmt.shazimed_times", Formats.Times(month.Count))));
        if (s.MostShazimed is { } most)
            Highlights.Children.Add(Highlight(Loc.T("stats.most_shazimed"), most.Track, Loc.F("fmt.shazimed_times", Formats.Times(most.Count))));
        if (s.FirstEver is { Track: { } firstTrack } first)
            Highlights.Children.Add(Highlight(Loc.T("stats.first_ever"), firstTrack, Formats.Full(first.DetectedAt)));

        ArtistList.ItemsSource = Rank(s.TopArtists);
        AppList.ItemsSource = Rank(s.TopApps);
        AppsSection.Visibility = s.TopApps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        GenreList.ItemsSource = s.TopGenres.Count > 0 ? Rank(s.TopGenres) : new[] { Row(0, Loc.T("stats.no_genre"), 0, 1, "") };

        int total = Math.Max(1, s.PlayCount);
        string Share(int n) => $"{n} · {Math.Round(100.0 * n / total)} %";
        SourceList.ItemsSource = new[]
        {
            Row(0, Loc.T("home.son_du_pc"), s.PcCount, total, Share(s.PcCount)),
            Row(0, Loc.T("settings.micro"), s.MicCount, total, Share(s.MicCount)),
            Row(0, Loc.T("mainwin.auto_shazim"), s.AutoCount, total, Share(s.AutoCount)),
            Row(0, Loc.T("detail.manual"), s.ManualCount, total, Share(s.ManualCount)),
        };
    }

    private static object[] Rank(IReadOnlyList<NamedCount> items)
    {
        int max = Math.Max(1, items.Count > 0 ? items.Max(i => i.Count) : 1);
        return items.Select((x, i) => Row(i + 1, x.Name, x.Count, max, Formats.Times(x.Count))).ToArray();
    }

    private static object Row(int rank, string name, int count, int max, string countText, double width = 300) => new
    {
        Rank = rank > 0 ? rank.ToString() : "",
        Name = name,
        BarWidth = width * count / Math.Max(1, max),
        CountText = countText
    };

    /// <summary>A card with the artwork, a label, the track and a detail line. Click opens the track.</summary>
    private UIElement Highlight(string label, Track track, string detail)
    {
        var art = new Grid { Width = 64, Height = 64, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
        var placeholder = new Border { CornerRadius = new CornerRadius(8) };
        placeholder.SetResourceReference(Border.BackgroundProperty, "ArtPlaceholderBrush");
        placeholder.Child = new TextBlock
        {
            Text = ArtInitial.Of(track), Style = (Style)FindResource("SectionTitle"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        art.Children.Add(placeholder);
        if (_art.Convert(track.AlbumArtUrl, typeof(ImageSource), "64", null!) is ImageSource img)
            art.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill } });

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var labelText = new TextBlock { Text = label, Style = (Style)FindResource("MutedText"), FontSize = 11 };
        labelText.SetResourceReference(TextBlock.ForegroundProperty, "SignalBrush");
        texts.Children.Add(labelText);
        texts.Children.Add(new TextBlock { Text = track.DisplayTitle, Style = (Style)FindResource("BodyText"), FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 0) });
        texts.Children.Add(new TextBlock { Text = track.DisplayArtist, Style = (Style)FindResource("MutedText"), FontSize = 12 });
        texts.Children.Add(new TextBlock { Text = detail, Style = (Style)FindResource("MutedText"), FontSize = 11, Margin = new Thickness(0, 3, 0, 0) });

        var row = new DockPanel();
        DockPanel.SetDock(art, Dock.Left);
        row.Children.Add(art);
        row.Children.Add(texts);

        var button = new Button
        {
            Style = (Style)FindResource("BaseButton"), Content = new Border { Style = (Style)FindResource("Panel"), Child = row },
            Margin = new Thickness(0, 0, 12, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0),
            ToolTip = $"{track.DisplayArtist} – {track.DisplayTitle}"
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{label} : {track.DisplayTitle}, {track.DisplayArtist}");
        button.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.ShowTrack(track);
        return button;
    }

    // ===== Year recap =====

    private int RecapYear => YearRecap.DefaultYear(DateTime.Now);

    private void Recap_Click(object sender, RoutedEventArgs e)
    {
        var library = App.Current.Services.GetRequiredService<LibraryService>();
        async Task<YearRecap> Compute(int year)
        {
            var detections = await library.GetHistoryAsync(int.MaxValue);
            var tracks = (await library.GetAllAsync()).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
            return YearRecap.Compute(year, detections, tracks, _listens.All());
        }
        new YearRecapWindow(Window.GetWindow(this), RecapYear, Compute).ShowDialog();
    }
}
