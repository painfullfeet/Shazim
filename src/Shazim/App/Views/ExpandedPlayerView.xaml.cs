using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Lyrics;
using Shazim.Core.Video;

namespace Shazim.App.Views;

/// <summary>
/// The player in big: video (or artwork), title, "not the right video?" and synced lyrics. Podcast episodes have
/// their own page, in ExpandedPlayerView.Episode.cs.
/// </summary>
public partial class ExpandedPlayerView : UserControl
{
    private readonly PlayerService _player;
    private readonly LyricsService _lyricsService;
    private readonly LyricsTranslator _translator;
    private readonly NowPlayingService _now;
    private readonly SettingsService _settings;
    private (string Size, string Align, string Extras) _look;
    /// <summary>Offset of the current song's lyrics (seconds added to the position), remembered per song.</summary>
    private double _offset;
    private TrackLyrics? _lyrics;
    private string? _lyricsFor;
    private int _currentLine = -1;
    private readonly List<TextBlock> _lines = new();

    public ExpandedPlayerView()
    {
        InitializeComponent();
        var services = App.Current.Services;
        _podcasts = services.GetRequiredService<Core.Podcasts.PodcastService>();
        _podcasts.EpisodeChanged += id => Dispatcher.BeginInvoke(() => { if (IsVisible && _episode?.Episode.Id == id) _episode.Refresh(); });
        _player = services.GetRequiredService<PlayerService>();
        _lyricsService = services.GetRequiredService<LyricsService>();
        _translator = services.GetRequiredService<LyricsTranslator>();
        _now = services.GetRequiredService<NowPlayingService>();
        _settings = services.GetRequiredService<SettingsService>();
        // A new text size or alignment: lay the lyrics out again.
        _settings.Saved += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            var l = _settings.GetSettings().Lyrics;
            var look = (l.Size, l.Align, l.Extras);
            if (look == _look) return;
            _lyricsFor = null;
            if (IsVisible) UpdateAll();
        });
        _now.Changed += (_, _) => { if (IsVisible) RefreshNudge(); };
        _now.LyricsReplaced += (_, t) => { if (t.Id == _lyricsFor) { _lyricsFor = null; if (IsVisible) UpdateAll(); } };
        _player.PropertyChanged += OnPlayerChanged;
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.Position) or nameof(PlayerService.IsPlaying))
            {
                _anchorPos = _player.Position;
                _anchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        };
        VideoPopup.Opened += (_, _) =>
        {
            VideoChoice.IsHitTestVisible = false;
            VideoList.ItemsSource = _player.Candidates.Select(c => new Choice(c, c.Title, c.ThumbnailUrl, string.Join("   ", new[]
            {
                c.Kind == "song" ? Loc.T("player.listen") : c.Kind == "clip" ? Loc.T("player.watch") : "", c.Channel,
                c.Seconds > 0 ? TimeSpan.FromSeconds(c.Seconds).ToString(c.Seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "",
            }.Where(x => x.Length > 0)))).ToList();
        };
        VideoPopup.Closed += (_, _) => VideoChoice.IsHitTestVisible = true;
        IsVisibleChanged += (_, _) => { if (IsVisible) { UpdateAll(); StartRendering(); } else StopRendering(); };
        // Lyrics beside the video when there is room (from the default window size up).
        SizeChanged += (_, _) => PlaceLyrics();
        _clock = services.GetRequiredService<LyricsClock>();
    }

    private sealed record Choice(VideoCandidate Video, string Title, string ThumbnailUrl, string Line);

    private readonly LyricsClock _clock;
    private bool _fullScreen;

    /// <summary>Set by the window: the lyrics then take two fifths of the screen, in letters read from the sofa.</summary>
    public bool FullScreen
    {
        get => _fullScreen;
        set
        {
            if (_fullScreen == value) return;
            _fullScreen = value;
            PlaceLyrics();
            _lyricsFor = null;
            if (IsVisible) UpdateAll();
        }
    }

    private void PlaceLyrics() =>
        LyricsColumn.Width = new GridLength(ActualWidth < 760 ? 0 : _fullScreen ? ActualWidth * 0.42 : ActualWidth < 1100 ? 290 : 360);

    private void Full_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.SetFullScreen(!_fullScreen);
    private void Listen_Click(object sender, RoutedEventArgs e) => _player.ShowClip(false);
    private void Watch_Click(object sender, RoutedEventArgs e) => _player.ShowClip(true);

    /// <summary>Where MainWindow lays the video in this view.</summary>
    public FrameworkElement VideoArea => BigArt;

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsVisible) return;
        if (e.PropertyName is nameof(PlayerService.Position) or nameof(PlayerService.Duration) or nameof(PlayerService.IsLoading)) return;
        if (e.PropertyName == nameof(PlayerService.IsFavorite)) { LikeButton.IsChecked = FollowToggle.IsChecked = _player.IsFavorite; return; }
        UpdateAll();
    }

    private void UpdateAll()
    {
        var t = _player.Current;
        if (t == null) return;
        MusicPanel.Visibility = _player.IsPodcast ? Visibility.Collapsed : Visibility.Visible;
        EpisodePanel.Visibility = _player.IsPodcast ? Visibility.Visible : Visibility.Collapsed;
        Backdrop.Opacity = _player.IsPodcast ? 0.3 : 0.55; // the episode's stage is what shines
        if (_player.IsPodcast) { ShowEpisode(t); return; }
        TitleText.Text = t.DisplayTitle;
        MetaText.Text = string.Join("  ·  ", new[] { t.DisplayArtist, t.Album, t.ReleaseYear }.Where(s => !string.IsNullOrWhiteSpace(s)));
        NoticeText.Text = _player.Notice;
        NoticeText.Visibility = string.IsNullOrEmpty(_player.Notice) ? Visibility.Collapsed : Visibility.Visible;
        LikeButton.IsChecked = _player.IsFavorite;
        VideoChoice.Visibility = _player.Candidates.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        VersionPanel.Visibility = _player.IsRadio ? Visibility.Collapsed : Visibility.Visible;
        WatchButton.IsChecked = _player.WantsClip;
        ListenButton.IsChecked = !_player.WantsClip;
        KaraokeButton.Visibility = _player.IsClip ? Visibility.Collapsed : Visibility.Visible; // full screen shows the clip with its lyrics

        var art = t.HasArtwork
            ? (ImageSource?)new ArtworkConverter().Convert(t.AlbumArtUrl, typeof(ImageSource), "600", System.Globalization.CultureInfo.InvariantCulture)
            : null;
        BigArt.Background = art != null ? new ImageBrush(art) { Stretch = Stretch.UniformToFill } : (Brush)FindResource("ArtPlaceholderBrush");
        Backdrop.Background = art != null ? new ImageBrush(art) { Stretch = Stretch.UniformToFill } : null;

        if (_lyricsFor != t.Id) _ = LoadLyricsAsync(t);
        else NudgePanel.Visibility = _lyrics is { IsSynced: true } && FollowsSong ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadLyricsAsync(Core.Models.Track track)
    {
        _lyricsFor = track.Id;
        _lyrics = null;
        _currentLine = -1;
        _lines.Clear();
        _fills.Clear();
        LyricsPanel.Children.Clear();
        TapHint.Visibility = Visibility.Collapsed;
        RefreshNudge();
        WrongLyricsButton.Visibility = Visibility.Collapsed;
        LyricsEmpty.Text = Loc.T("player.lyrics_loading");
        LyricsEmpty.Visibility = Visibility.Visible;

        TrackLyrics? lyrics = null;
        try { lyrics = await _lyricsService.GetAsync(track); } catch (Exception) { }
        if (_lyricsFor != track.Id) return;
        _lyrics = lyrics;

        WrongLyricsButton.Visibility = Visibility.Visible;
        WrongLyricsButton.IsEnabled = true;
        if (lyrics == null || lyrics.IsEmpty)
        {
            LyricsEmpty.Text = Loc.T(lyrics?.IsInstrumental == true ? "player.instrumental" : "player.no_lyrics");
            return;
        }
        LyricsEmpty.Visibility = Visibility.Collapsed;
        RefreshNudge();
        var ls = _settings.GetSettings().Lyrics;
        _look = (ls.Size, ls.Align, ls.Extras);
        double size = (_fullScreen ? Math.Clamp(ActualWidth / 42, 28, 60) : 21) * LyricsLook.Scale(ls.Size);
        var align = LyricsLook.Alignment(ls.Align);
        var paper = (TryFindResource("PaperBrush") as SolidColorBrush)?.Color ?? Colors.White;
        var rest = Color.FromArgb(0x5A, paper.R, paper.G, paper.B);
        for (int n = 0; n < lyrics.Lines.Count; n++)
        {
            var line = lyrics.Lines[n];
            var tb = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, FontSize = size, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 16),
                TextAlignment = align,
                Opacity = lyrics.IsSynced ? 0.42 : 0.85,
                Cursor = lyrics.IsSynced ? Cursors.Hand : null,
                Tag = line.Time
            };
            tb.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
            var fills = new List<(GradientStop A, GradientStop B, TimeSpan Start, TimeSpan Length)>();
            if (lyrics.IsSynced && line.Words is { Count: > 0 } words)
            {
                // Word by word: each word gets its own sweep, timed by the lyrics.
                foreach (var w in words)
                {
                    var (brush, a, b) = Sweep(paper, rest);
                    tb.Inlines.Add(new System.Windows.Documents.Run(w.Text) { Foreground = brush });
                    fills.Add((a, b, w.Start, w.Duration));
                }
            }
            else if (lyrics.IsSynced)
            {
                // Line by line: the sweep lasts until the next line.
                tb.Text = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text;
                var (brush, a, b) = Sweep(paper, rest);
                tb.Foreground = brush;
                var next = n + 1 < lyrics.Lines.Count ? lyrics.Lines[n + 1].Time : line.Time + TimeSpan.FromSeconds(4);
                fills.Add((a, b, line.Time, TimeSpan.FromTicks(Math.Clamp((next - line.Time).Ticks, TimeSpan.FromSeconds(0.5).Ticks, TimeSpan.FromSeconds(8).Ticks))));
            }
            else
            {
                tb.Text = line.Text.Length == 0 ? " " : line.Text;
                tb.SetResourceReference(TextBlock.ForegroundProperty, "PaperBrush");
            }
            if (lyrics.IsSynced) tb.MouseLeftButtonUp += (_, _) =>
            {
                if (!FollowsSong || tb.Tag is not TimeSpan ts || _player.Duration <= 0) return;
                // On a clip with its own timing, the line clicked is the one being heard: the lyrics follow from there.
                if (!_clock.Fits) _now.AddNudge(ts.TotalSeconds - NowSeconds() - 0.08 is var d && Math.Abs(d) < 0.01 ? 0.01 : d, _player.Current);
                else _player.Seek((ts.TotalSeconds - _offset) / _player.Duration);
            };
            _lines.Add(tb);
            _fills.Add(fills);
            LyricsPanel.Children.Add(tb);
        }
        if (LyricsExtrasView.Wanted(ls.Extras)) _ = AddExtrasAsync(track, lyrics, ls.Extras, size, align);
    }

    /// <summary>Romanization and/or translation under each line, once Google answered.</summary>
    private async Task AddExtrasAsync(Core.Models.Track track, TrackLyrics lyrics, string mode, double size, TextAlignment align)
    {
        LyricsExtras? extras = null;
        try { extras = await _translator.GetAsync(track.Id, lyrics, LyricsExtrasView.TargetLanguage()); } catch (Exception) { }
        if (extras == null || _lyricsFor != track.Id || !ReferenceEquals(_lyrics, lyrics)) return;
        for (int i = _lines.Count - 1; i >= 0; i--)
        {
            if (LyricsExtrasView.Text(extras, mode, i) is not { } text) continue;
            _lines[i].Margin = new Thickness(0, 0, 0, 2);
            int at = LyricsPanel.Children.IndexOf(_lines[i]) + 1;
            LyricsPanel.Children.Insert(at, LyricsExtrasView.Make(text, Math.Round(size * 0.62), align, new Thickness(0, 0, 0, 16)));
        }
    }

    /// <summary>A brush whose sung part (left) grows when the two middle stops move right.</summary>
    private static (LinearGradientBrush Brush, GradientStop A, GradientStop B) Sweep(Color sung, Color rest)
    {
        var a = new GradientStop(sung, 0);
        var b = new GradientStop(rest, 0);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0), GradientStops = { new GradientStop(sung, 0), a, b, new GradientStop(rest, 1) } };
        return (brush, a, b);
    }

    private static void SetFill((GradientStop A, GradientStop B, TimeSpan Start, TimeSpan Length) f, double p)
    {
        p = Math.Clamp(p, 0, 1);
        f.A.Offset = p;
        f.B.Offset = p >= 1 ? 1 : Math.Min(1, p + 0.08); // soft edge
    }

    private readonly List<List<(GradientStop A, GradientStop B, TimeSpan Start, TimeSpan Length)>> _fills = new();
    private double _anchorPos;
    private long _anchorTicks;
    private bool _rendering;

    /// <summary>Lyrics follow the clock of full songs (video or audio engine), not previews or radios.</summary>
    private bool FollowsSong => _player.Mode is PlayerMode.Video or PlayerMode.Local && !_player.IsRadio;

    /// <summary>Where the song is now, smoothed between the player's position updates.</summary>
    private double NowSeconds()
    {
        if (!_player.IsPlaying || _player.IsLoading) return _anchorPos;
        double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - _anchorTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
        return _anchorPos + Math.Min(elapsed, 1.0);
    }

    private void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!IsVisible) { StopRendering(); return; }
        FollowLyrics();
    }

    /// <summary>Lights up the line being sung and sweeps its words (only for full songs: a preview's clock is not the song's).</summary>
    private void FollowLyrics()
    {
        if (_lyrics is not { IsSynced: true } || !FollowsSong || _lines.Count == 0) return;
        bool fits = _clock.Fits;
        if ((TapHint.Visibility == Visibility.Visible) == fits)
        {
            TapHint.Visibility = fits ? Visibility.Collapsed : Visibility.Visible;
            _currentLine = -2;
            if (!fits) for (int i = 0; i < _lines.Count; i++) { _lines[i].BeginAnimation(OpacityProperty, null); _lines[i].Opacity = 0.85; foreach (var f in _fills[i]) SetFill(f, 1); }
        }
        if (!fits) return;
        var now = TimeSpan.FromSeconds(Math.Max(0, NowSeconds() + 0.08 + _offset));
        int index = _lyrics.IndexAt(now);
        if (index != _currentLine)
        {
            int previous = _currentLine;
            _currentLine = index;
            for (int i = 0; i < _lines.Count; i++)
            {
                double target = i == index ? 1 : Math.Abs(i - index) == 1 ? 0.6 : 0.36;
                if (Shell.ReduceMotion) _lines[i].Opacity = target;
                else _lines[i].BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(240)));
                if (i != index) foreach (var f in _fills[i]) SetFill(f, i < index ? 1 : 0);
            }
            if (index >= 0 && index < _lines.Count)
            {
                if (Math.Abs(index - previous) == 1) LyricFx.Enter(_lines[index], 0.94, 8);
                var y = _lines[index].TransformToAncestor(LyricsPanel).Transform(new Point(0, 0)).Y;
                LyricFx.GlideTo(LyricsScroll, Math.Max(0, y - LyricsScroll.ActualHeight * 0.35));
            }
        }
        if (index >= 0 && index < _fills.Count)
            foreach (var f in _fills[index])
                SetFill(f, f.Length.TotalSeconds <= 0 ? 1 : (now - f.Start).TotalSeconds / f.Length.TotalSeconds);
    }

    private async void Like_Click(object sender, RoutedEventArgs e)
    {
        await _player.ToggleFavoriteAsync();
        LikeButton.IsChecked = FollowToggle.IsChecked = _player.IsFavorite;
        if (_player.IsFavorite && !Shell.ReduceMotion) PlayerBar.Pop((FrameworkElement)sender);
    }

    /// <summary>Karaoke on the whole screen, following this song.</summary>
    private void Karaoke_Click(object sender, RoutedEventArgs e)
    {
        var services = App.Current.Services;
        var w = new KaraokeWindow(services.GetRequiredService<LyricsClock>(), _player, _now, LyricsLook.Scale(_settings.GetSettings().Lyrics.Size))
        {
            Owner = Window.GetWindow(this)
        };
        w.Show();
        w.Activate();
    }

    private void Collapse_Click(object sender, RoutedEventArgs e) => _player.IsExpanded = false;

    private void VideoList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(VideoList, d) is ListBoxItem { DataContext: Choice { Video: var v } })
        {
            VideoPopup.IsOpen = false;
            _player.ChooseVideo(v);
        }
    }

    /// <summary>Shows the "− 0 s +" buttons for synced lyrics that follow the song.</summary>
    private void RefreshNudge()
    {
        _offset = _now.NudgeFor(_player.Current);
        bool show = _lyrics is { IsSynced: true } && FollowsSong;
        NudgePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NudgeText.Content = Loc.F("lyrics.nudge", _offset.ToString("+0.0;-0.0;0", Loc.Instance.Culture));
        _currentLine = -2; // redraw the sung line at the new timing
    }

    /// <summary>"Wrong lyrics?": the next source; the view reloads through LyricsReplaced.</summary>
    private async void WrongLyrics_Click(object sender, RoutedEventArgs e)
    {
        if (_player.Current is not { } track) return;
        WrongLyricsButton.IsEnabled = false;
        var other = await _now.TryOtherLyricsAsync(track, _lyrics?.Source);
        if (other == null && _lyricsFor == track.Id)
        {
            WrongLyricsButton.IsEnabled = true;
            WrongLyricsButton.ToolTip = Loc.T("lyrics.wrong_none");
        }
    }

    private void NudgeEarlier_Click(object sender, RoutedEventArgs e) => _now.AddNudge(-LyricsOffsets.Step, _player.Current);
    private void NudgeLater_Click(object sender, RoutedEventArgs e) => _now.AddNudge(LyricsOffsets.Step, _player.Current);
    private void NudgeReset_Click(object sender, RoutedEventArgs e) => _now.ResetNudge(_player.Current);

    private void VideoChoice_Click(object sender, RoutedEventArgs e) => VideoPopup.IsOpen = !VideoPopup.IsOpen;
}
