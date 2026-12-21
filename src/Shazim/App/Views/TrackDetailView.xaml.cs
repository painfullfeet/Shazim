using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Models;
using Shazim.Core.Services;

namespace Shazim.App.Views;

/// <summary>
/// Full track sheet: artwork, preview, platforms, details and listening history.
/// Used for the home result and for the library pop-up.
/// </summary>
public partial class TrackDetailView : UserControl
{
    private readonly LibraryService _library;
    private readonly PreviewPlayer _player;
    private readonly ArtworkConverter _art = new();
    private readonly bool _showHistory;
    private readonly Core.Services.TrackExtrasService _extras;
    private Track? _track;

    public TrackDetailView(IServiceProvider services, bool showHistory, bool allowDelete)
    {
        _library = services.GetRequiredService<LibraryService>();
        _player = services.GetRequiredService<PreviewPlayer>();
        _extras = services.GetRequiredService<Core.Services.TrackExtrasService>();
        _showHistory = showHistory;
        _now = services.GetRequiredService<NowPlayingService>();
        _translator = services.GetRequiredService<Core.Lyrics.LyricsTranslator>();
        var settings = services.GetRequiredService<SettingsService>();
        _settingsLyricsEnabled = () => settings.GetSettings().Lyrics.Enabled;
        _lyricsLook = () => settings.GetSettings().Lyrics;
        InitializeComponent();
        _lyricsTimer.Tick += (_, _) => Tick();

        DeleteButton.Visibility = allowDelete ? Visibility.Visible : Visibility.Collapsed;
        _player.PropertyChanged += OnPlayerChanged;
        _now.Changed += OnNowPlayingChanged;
        Unloaded += (_, _) =>
        {
            _player.PropertyChanged -= OnPlayerChanged;
            _now.Changed -= OnNowPlayingChanged;
            _lyricsTimer.Stop();
            if (_rendering) { _rendering = false; CompositionTarget.Rendering -= OnRendering; }
        };
        Loaded += (_, _) =>
        {
            _player.PropertyChanged -= OnPlayerChanged; _player.PropertyChanged += OnPlayerChanged;
            _now.Changed -= OnNowPlayingChanged; _now.Changed += OnNowPlayingChanged;
            UpdatePlayer();
            if (_lyrics != null) UpdateLive();
        };
    }

    public Track? Track => _track;

    /// <summary>
    /// Shazam-style reveal: the artwork springs in, then each section rises in turn.
    /// </summary>
    public void PlayReveal()
    {
        if (Shell.ReduceMotion) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var artScale = new ScaleTransform(1, 1);
        ArtBox.RenderTransformOrigin = new Point(0.5, 0.5);
        ArtBox.RenderTransform = artScale;
        var spring = new DoubleAnimation(0.82, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut } };
        artScale.BeginAnimation(ScaleTransform.ScaleXProperty, spring);
        artScale.BeginAnimation(ScaleTransform.ScaleYProperty, spring);
        ArtBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));

        int i = 0;
        foreach (UIElement child in Body.Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            var delay = TimeSpan.FromMilliseconds(70 + 55 * i++);
            var shift = new TranslateTransform();
            child.RenderTransform = shift;
            child.Opacity = 0;
            child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = delay, EasingFunction = ease });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(340)) { BeginTime = delay, EasingFunction = ease });
        }
    }

    /// <summary>Extra room at the top (for a back button laid over the sheet).</summary>
    public void SetTopInset(double top) => Body.Margin = new Thickness(36, top, 36, 28);

    /// <summary>Raised after the user deleted the track.</summary>
    public event EventHandler? Deleted;

    public async Task ShowAsync(Track track, string? badge = null)
    {
        _track = track;
        Scroller.ScrollToTop();

        Badge.Text = badge ?? "";
        Badge.Visibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible;
        TitleText.Text = track.DisplayTitle;
        ArtistText.Text = track.DisplayArtist;
        MetaText.Text = track.MetaLine;
        MetaText.Visibility = string.IsNullOrEmpty(track.MetaLine) ? Visibility.Collapsed : Visibility.Visible;
        ArtInitial.Text = Infrastructure.ArtInitial.Of(track);
        ArtBrush.ImageSource = _art.Convert(track.AlbumArtUrl, typeof(ImageSource), "200", null!) as ImageSource;
        Backdrop.Source = _art.Convert(track.AlbumArtUrl, typeof(ImageSource), "120", null!) as ImageSource;
        FavButton.IsChecked = track.IsFavorite;
        ShazamButton.Visibility = track.FindLink("Shazam") != null ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.IsEnabled = track.HasPreview;
        PlayButton.ToolTip = track.HasPreview ? null : Loc.T("detail.no_preview");
        StatusText.Text = "";

        BuildPlatforms(track);
        UpdateDownloadButton();
        BuildInfo(track);
        UpdatePlayer();
        _ = LoadLyricsAsync(track);
        await LoadHistoryAsync(track);
    }

    // ===== Paroles =====

    private readonly NowPlayingService _now;
    private readonly Core.Lyrics.LyricsTranslator _translator;
    /// <summary>One TextBlock per lyric line (the panel also holds translations between them).</summary>
    private readonly List<TextBlock> _lineBlocks = new();
    private readonly System.Windows.Threading.DispatcherTimer _lyricsTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private Core.Lyrics.TrackLyrics? _lyrics;
    private int _currentLine = -2;

    private async Task LoadLyricsAsync(Track track)
    {
        _lyricsTimer.Stop();
        _lyrics = null;
        _currentLine = -2;
        LyricsLines.Children.Clear();
        _lineBlocks.Clear();
        NudgePanel.Visibility = Visibility.Collapsed;
        if (!_settingsLyricsEnabled()) { LyricsSection.Visibility = Visibility.Collapsed; return; }

        LyricsSection.Visibility = Visibility.Visible;
        LyricsBadge.Text = "";
        LyricsLines.Children.Add(LyricText(Loc.T("lyrics.loading"), muted: true));

        var lyrics = _now.Track?.Id == track.Id && _now.Lyrics != null ? _now.Lyrics : await _now.GetLyricsAsync(track);
        if (_track?.Id != track.Id) return;
        ShowLyrics(lyrics);
    }

    private Func<bool> _settingsLyricsEnabled = () => true;
    private Func<LyricsSettings> _lyricsLook = () => new LyricsSettings();

    private void ShowLyrics(Core.Lyrics.TrackLyrics? lyrics)
    {
        var look = _lyricsLook();
        _scale = LyricsLook.Scale(look.Size);
        _align = LyricsLook.Alignment(look.Align);
        _lyrics = lyrics;
        LyricsSourceText.Text = Loc.F("lyrics.source_named", lyrics?.Source ?? "LRCLIB");
        WrongLyricsButton.Visibility = _track != null ? Visibility.Visible : Visibility.Collapsed;
        WrongLyricsButton.IsEnabled = true;
        _currentLine = -2;
        LyricsLines.Children.Clear();
        _lineBlocks.Clear();
        if (lyrics == null || (lyrics.IsEmpty && !lyrics.IsInstrumental))
        {
            LyricsLines.Children.Add(LyricText(Loc.T("lyrics.none"), muted: true));
            LyricsBadge.Text = "";
            NudgePanel.Visibility = Visibility.Collapsed;
            return;
        }
        if (lyrics.IsEmpty)
        {
            LyricsLines.Children.Add(LyricText(Loc.T("lyrics.instrumental"), muted: true));
            return;
        }
        _lineBlocks.Clear();
        foreach (var line in lyrics.Lines)
        {
            var block = LyricText(line.Text.Length == 0 ? "♪" : line.Text, muted: false);
            _lineBlocks.Add(block);
            LyricsLines.Children.Add(block);
        }
        UpdateLive();
        if (_track != null && LyricsExtrasView.Wanted(look.Extras)) _ = AddExtrasAsync(_track, lyrics, look.Extras);
    }

    private TextBlock LyricText(string text, bool muted)
    {
        var t = new TextBlock
        {
            // Bigger as soon as there are lyrics; the sung line grows further when live.
            Text = text, Tag = text, TextWrapping = TextWrapping.Wrap, FontSize = muted ? 15 : BaseLyricSize, Margin = new Thickness(0, 5, 0, 5),
            TextAlignment = muted ? TextAlignment.Left : _align,
            FontFamily = (FontFamily)FindResource("BodyFont")
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "MistBrush" : "PaperBrush");
        return t;
    }

    // ===== Clock of the lyrics: Shazim's player when it plays this song, else the last Shazam =====

    private double _anchorPos;
    private long _anchorTicks;
    private bool _rendering;
    private readonly List<(System.Windows.Media.GradientStop A, System.Windows.Media.GradientStop B, TimeSpan Start, TimeSpan Length)> _fills = new();

    private static string SongKey(Track t) => Core.Lyrics.LyricsOffsets.Key(t);

    /// <summary>This song is playing in full in Shazim's player: its clock is exact.</summary>
    private bool PlayerFollows =>
        _track != null && Full.Current is { } c && SongKey(c) == SongKey(_track) &&
        Full.Mode is PlayerMode.Video or PlayerMode.Local && !Full.IsRadio;

    /// <summary>Where the song is now (seconds), or null when nothing tells.</summary>
    private double? LivePosition()
    {
        if (PlayerFollows)
        {
            double pos = _anchorPos;
            if (Full.IsPlaying && !Full.IsLoading)
                pos += Math.Min(1.0, (System.Diagnostics.Stopwatch.GetTimestamp() - _anchorTicks) / (double)System.Diagnostics.Stopwatch.Frequency);
            return pos + _now.NudgeFor(_track);
        }
        return _track != null && _now.IsLive(_track.Id, DateTime.UtcNow) ? _now.Position(DateTime.UtcNow)?.TotalSeconds : null;
    }

    /// <summary>Live when this track is the one playing now: highlight + follow, else plain text.</summary>
    private void UpdateLive()
    {
        bool player = PlayerFollows;
        bool live = _lyrics is { IsSynced: true } && _track != null && (player || _now.IsLive(_track.Id, DateTime.UtcNow));
        LyricsBadge.Text = live ? Loc.T(player ? "lyrics.live_player" : "lyrics.live") : "";
        NudgePanel.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        NudgeText.Text = Loc.F("lyrics.nudge", _now.NudgeFor(_track).ToString("+0.0;-0.0;0", Loc.Instance.Culture));
        if (live && IsLoaded)
        {
            if (!_rendering) { _rendering = true; CompositionTarget.Rendering += OnRendering; }
        }
        else
        {
            if (_rendering) { _rendering = false; CompositionTarget.Rendering -= OnRendering; }
            if (_currentLine != -2) Highlight(-1, live: false);
        }
        if (live) Tick();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!IsLoaded) { _rendering = false; CompositionTarget.Rendering -= OnRendering; return; }
        Tick();
    }

    private void Tick()
    {
        if (_lyrics == null || _track == null) return;
        if (LivePosition() is not { } pos) { UpdateLive(); return; }
        var now = TimeSpan.FromSeconds(pos + 0.08);
        Highlight(_lyrics.IndexAt(now), live: true);
        foreach (var f in _fills)
        {
            double p = f.Length.TotalSeconds <= 0 ? 1 : (now - f.Start).TotalSeconds / f.Length.TotalSeconds;
            p = Math.Clamp(p, 0, 1);
            f.A.Offset = p;
            f.B.Offset = p >= 1 ? 1 : Math.Min(1, p + 0.08);
        }
    }

    /// <summary>The sung line gets a sweep per word (word-by-word lyrics) or one for the whole line.</summary>
    private void PrepareFill(TextBlock t, int i, Color sung, Color rest)
    {
        _fills.Clear();
        var lines = _lyrics!.Lines;
        (System.Windows.Media.LinearGradientBrush, System.Windows.Media.GradientStop, System.Windows.Media.GradientStop) Sweep()
        {
            var a = new System.Windows.Media.GradientStop(sung, 0);
            var b = new System.Windows.Media.GradientStop(rest, 0);
            return (new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                GradientStops = { new System.Windows.Media.GradientStop(sung, 0), a, b, new System.Windows.Media.GradientStop(rest, 1) } }, a, b);
        }
        if (lines[i].Words is { Count: > 0 } words)
        {
            t.Inlines.Clear();
            foreach (var w in words)
            {
                var (brush, a, b) = Sweep();
                t.Inlines.Add(new System.Windows.Documents.Run(w.Text) { Foreground = brush });
                _fills.Add((a, b, w.Start, w.Duration));
            }
        }
        else
        {
            var (brush, a, b) = Sweep();
            t.Foreground = brush;
            var next = i + 1 < lines.Count ? lines[i + 1].Time : lines[i].Time + TimeSpan.FromSeconds(4);
            var len = next - lines[i].Time;
            _fills.Add((a, b, lines[i].Time, len < TimeSpan.FromSeconds(0.5) ? TimeSpan.FromSeconds(0.5) : len > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : len));
        }
    }

    // Usual sizes, times the "text size" setting.
    private double _scale = 1;
    private TextAlignment _align = TextAlignment.Left;
    private double BaseLyricSize => 18 * _scale;
    private double LiveLyricSize => 28 * _scale;

    private void Highlight(int index, bool live)
    {
        if (index == _currentLine) return;
        int previous = _currentLine;
        _currentLine = index;
        LyricsScroller.MaxHeight = live ? 460 : 340;
        var sung = (Color)FindResource("SignalColor");
        var rest = (Color)FindResource("PaperColor");
        for (int i = 0; i < _lineBlocks.Count; i++)
        {
            var t = _lineBlocks[i];
            bool current = live && i == index;
            double opacity = !live || current ? 1 : i < index ? 0.38 : Math.Max(0.45, 0.8 - (i - index) * 0.08);
            if (current)
            {
                t.FontWeight = FontWeights.Bold;
                t.FontSize = LiveLyricSize;
                // Karaoke: the fill follows the clock every frame (Tick), word by word when timed.
                PrepareFill(t, i, sung, rest);
                LyricFx.Enter(t, BaseLyricSize / LiveLyricSize);
            }
            else
            {
                bool wasCurrent = i == previous && t.FontSize > BaseLyricSize;
                if (t.Inlines.Count > 1 && t.Tag is string plain) t.Text = plain; // back from word-by-word runs
                t.FontWeight = FontWeights.Normal;
                t.FontSize = BaseLyricSize;
                t.SetResourceReference(TextBlock.ForegroundProperty, "PaperBrush");
                if (wasCurrent) LyricFx.Leave(t, LiveLyricSize / BaseLyricSize, opacity);
                else LyricFx.Still(t, opacity);
            }
        }
        // Glide so the line being sung sits a little above the middle of the box.
        if (live && index >= 0 && index < _lineBlocks.Count && _lineBlocks[index] is FrameworkElement line)
        {
            LyricsLines.UpdateLayout();
            var y = line.TransformToAncestor(LyricsLines).Transform(new Point(0, 0)).Y;
            LyricFx.GlideTo(LyricsScroller, Math.Max(0, y - LyricsScroller.ViewportHeight * 0.4 + line.ActualHeight / 2));
        }
    }

    private void OnNowPlayingChanged(object? sender, EventArgs e)
    {
        if (_track == null || _now.Track?.Id != _track.Id) { if (_lyrics != null) UpdateLive(); return; }
        if (_now.Lyrics != null && !ReferenceEquals(_now.Lyrics, _lyrics)) ShowLyrics(_now.Lyrics);
        else UpdateLive();
    }

    /// <summary>Romanization and/or translation under each line, once Google answered.</summary>
    private async Task AddExtrasAsync(Track track, Core.Lyrics.TrackLyrics lyrics, string mode)
    {
        Core.Lyrics.LyricsExtras? extras = null;
        try { extras = await _translator.GetAsync(track.Id, lyrics, LyricsExtrasView.TargetLanguage()); } catch (Exception) { }
        if (extras == null || _track?.Id != track.Id || !ReferenceEquals(_lyrics, lyrics)) return;
        for (int i = _lineBlocks.Count - 1; i >= 0; i--)
        {
            if (LyricsExtrasView.Text(extras, mode, i) is not { } text) continue;
            int at = LyricsLines.Children.IndexOf(_lineBlocks[i]) + 1;
            if (at <= 0) continue;
            LyricsLines.Children.Insert(at, LyricsExtrasView.Make(text, Math.Round(13 * _scale), _align, new Thickness(0, -3, 0, 7)));
        }
    }

    /// <summary>"Wrong lyrics?": shows the next source's lyrics, or says there are no others.</summary>
    private async void WrongLyrics_Click(object sender, RoutedEventArgs e)
    {
        if (_track is not { } track) return;
        WrongLyricsButton.IsEnabled = false;
        LyricsSourceText.Text = Loc.T("lyrics.wrong_searching");
        var other = await _now.TryOtherLyricsAsync(track, _lyrics?.Source);
        if (_track?.Id != track.Id) return;
        if (other != null) ShowLyrics(other);
        else
        {
            LyricsSourceText.Text = Loc.T("lyrics.wrong_none");
            WrongLyricsButton.IsEnabled = true;
        }
    }

    private void NudgeEarlier_Click(object sender, RoutedEventArgs e) { _now.AddNudge(-Core.Lyrics.LyricsOffsets.Step, _track); _currentLine = -2; UpdateLive(); }
    private void NudgeLater_Click(object sender, RoutedEventArgs e) { _now.AddNudge(Core.Lyrics.LyricsOffsets.Step, _track); _currentLine = -2; UpdateLive(); }

    // ===== Plateformes =====

    private void BuildPlatforms(Track track)
    {
        PlatformsPanel.Children.Clear();
        var links = track.Platforms.ToList();
        var youtube = track.FindLink("YouTube");

        foreach (var link in links)
        {
            PlatformsPanel.Children.Add(PlatformButton(link.Platform, link.Url, primary: true));
            if (link.Platform == "Apple Music" && Shell.HasCider) PlatformsPanel.Children.Add(CiderButton(track));
        }
        if (Shell.HasCider && !links.Any(l => l.Platform == "Apple Music")) PlatformsPanel.Children.Add(CiderButton(track));
        if (youtube != null)
            PlatformsPanel.Children.Add(PlatformButton("YouTube", youtube, primary: false));

        PlatformsSection.Visibility = PlatformsPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Cider, apart from Apple Music: opens Cider with "Artist Title" ready to paste in its search.</summary>
    private Button CiderButton(Track track)
    {
        var b = PlatformButton("Cider", "", primary: true);
        b.ToolTip = Loc.T("detail.open_cider_tip");
        b.Click += (s, _) => { if (Shell.OpenInCider(track) && s is FrameworkElement fe) PlaylistMenu.Flash(fe, Loc.T("detail.cider_copied")); };
        return b;
    }

    private Button PlatformButton(string platform, string url, bool primary)
    {
        // The platform's real logo in its colour (dot when there is no logo).
        FrameworkElement dot = BrandIcons.For(platform) is { } logo
            ? new System.Windows.Shapes.Path
            {
                Data = logo, Stretch = Stretch.Uniform, Width = 17, Height = 17, Margin = new Thickness(0, 0, 10, 0),
                Fill = new SolidColorBrush(PlatformColors.For(platform)), VerticalAlignment = VerticalAlignment.Center
            }
            : new System.Windows.Shapes.Ellipse
            {
                Width = 10, Height = 10, Margin = new Thickness(0, 0, 10, 0),
                Fill = new SolidColorBrush(PlatformColors.For(platform)), VerticalAlignment = VerticalAlignment.Center
            };
        var label = new TextBlock { Text = primary ? platform : Loc.T("detail.search_youtube"), VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, label } };
        var b = new Button
        {
            Content = content,
            Style = (Style)FindResource("LinkPill"),
            Padding = new Thickness(16, 10, 18, 10),
            Tag = url,
            ToolTip = primary ? (AppNameFor(platform) is { } app ? Loc.F("detail.open_in_app", app) : Loc.F("detail.listen_on", platform)) : Loc.T("detail.search_youtube_tip")
        };
        b.Click += (s, _) => Shell.OpenPlatform((string)((Button)s).Tag);
        return b;
    }

    // ===== Informations =====

    private void BuildInfo(Track track)
    {
        InfoGrid.Children.Clear();
        var released = AddInfo(Loc.T("detail.released"), track.ReleaseYear);
        AddInfo(Loc.T("detail.album"), track.Album);
        AddInfo(Loc.T("detail.genre"), track.Genre);
        AddInfo(Loc.T("detail.label"), track.Label);
        AddInfo(Loc.T("detail.shazimed"), Formats.Times(track.DetectionCount));
        if (track.FirstDetectedAt is { } first) AddInfo(Loc.T("detail.first_time"), Formats.Relative(first), Formats.Full(first));
        if (track.LastDetectedAt is { } last && track.DetectionCount > 1) AddInfo(Loc.T("detail.last_time"), Formats.Relative(last), Formats.Full(last));
        _ = AddExtrasAsync(track, released);
    }

    /// <summary>More facts from Deezer (exact release date, BPM, length, explicit, featured artists), when found.</summary>
    private async Task AddExtrasAsync(Track track, StackPanel? released)
    {
        var e = await _extras.GetAsync(track);
        if (_track?.Id != track.Id) return;
        if (e == null) { await AddMusicBrainzAsync(track, null); return; }
        if (e.ReleaseDateValue is { } date)
        {
            var text = date.ToString("d MMMM yyyy", Loc.Instance.Culture);
            if (released?.Children.Count == 2 && released.Children[1] is TextBlock v) v.Text = text;
            else AddInfo(Loc.T("detail.released"), text);
        }
        if (e.Bpm is { } bpm) AddInfo(Loc.T("detail.bpm"), Loc.F("detail.bpm_value", bpm));
        if (e.DurationSeconds is { } s) AddInfo(Loc.T("detail.duration"), TimeSpan.FromSeconds(s).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss"));
        if (e.Explicit) AddInfo(Loc.T("detail.explicit"), Loc.T("detail.explicit_yes"));
        var featured = e.Contributors.Where(c => !track.Artist.Contains(c, StringComparison.OrdinalIgnoreCase)).ToList();
        if (featured.Count > 0) AddInfo(Loc.T("detail.contributors"), string.Join(", ", featured));
        if (e.Isrc != null) AddInfo("ISRC", e.Isrc);
        await AddMusicBrainzAsync(track, e.Isrc);
    }

    /// <summary>From MusicBrainz: original release (when older than the album shown) and who made the song.</summary>
    private async Task AddMusicBrainzAsync(Track track, string? isrc)
    {
        var mb = await App.Current.Services.GetRequiredService<Core.Services.MusicBrainzService>().GetFactsAsync(track, isrc);
        if (mb == null || _track?.Id != track.Id) return;
        var year = mb.FirstRelease is { Length: >= 4 } fr ? fr[..4] : null;
        if (year != null && year != track.ReleaseYear) AddInfo(Loc.T("detail.first_release"), FormatDate(mb.FirstRelease!), Loc.T("detail.from_musicbrainz"));
        if (mb.OriginalRelease is { } orig && !string.Equals(orig, track.Album, StringComparison.OrdinalIgnoreCase))
            AddInfo(Loc.T("detail.original_release"), orig, Loc.T("detail.from_musicbrainz"));
        foreach (var group in mb.Credits.GroupBy(c => c.Key).Take(5))
            AddInfo(Loc.T("credit." + group.Key), string.Join(", ", group.Select(c => c.Value).Take(4)), Loc.T("detail.from_musicbrainz"));
    }

    private static string FormatDate(string d) =>
        DateTime.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var full)
            ? full.ToString("d MMMM yyyy", Loc.Instance.Culture)
            : DateTime.TryParseExact(d, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var month)
                ? month.ToString("MMMM yyyy", Loc.Instance.Culture) : d;

    private StackPanel? AddInfo(string label, string? value, string? tooltip = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var panel = new StackPanel { Margin = new Thickness(0, 6, 16, 10), ToolTip = tooltip };
        panel.Children.Add(new TextBlock { Text = label, Style = (Style)Resources["InfoLabel"] });
        panel.Children.Add(new TextBlock { Text = value, Style = (Style)Resources["InfoValue"] });
        InfoGrid.Children.Add(panel);
        return panel;
    }

    private async Task LoadHistoryAsync(Track track)
    {
        if (!_showHistory) { HistorySection.Visibility = Visibility.Collapsed; return; }

        var history = await _library.GetTrackHistoryAsync(track.Id);
        if (_track?.Id != track.Id) return;
        HistoryList.ItemsSource = history.Select(d => new
        {
            When = Formats.Full(d.DetectedAt),
            How = (d.IsAuto ? Loc.T("mainwin.auto_shazim") : Loc.T("detail.manual")) + (string.IsNullOrEmpty(d.AudioDevice) ? "" : " · " + d.AudioDevice)
        }).ToList();
        HistoryTitle.Text = history.Count > 1 ? Loc.F("detail.history_count", history.Count) : Loc.T("trackdetail.historique");
        HistorySection.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ===== Extrait =====

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e) => UpdatePlayer();

    private PlayerService Full => _full ??= Subscribe(App.Current.Services.GetRequiredService<PlayerService>());
    private PlayerService? _full;

    private PlayerService Subscribe(PlayerService p)
    {
        p.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.Position) or nameof(PlayerService.IsPlaying))
            {
                _anchorPos = p.Position;
                _anchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            if (e.PropertyName is nameof(PlayerService.Current) or nameof(PlayerService.IsPlaying) or nameof(PlayerService.IsLoading) or nameof(PlayerService.Position))
                Dispatcher.BeginInvoke(UpdatePlayer);
            if (e.PropertyName is nameof(PlayerService.Current) or nameof(PlayerService.Mode))
                Dispatcher.BeginInvoke(() => { if (_lyrics != null) { _currentLine = -2; UpdateLive(); } });
        };
        return p;
    }

    /// <summary>The big button plays the whole song in the bottom player (or pauses it).</summary>
    private void UpdatePlayer()
    {
        var full = Full;
        bool mine = _track != null && full.Current != null && full.Current.Id == _track.Id;
        bool playing = mine && full.IsPlaying;
        PlayIcon.Data = IconView.Get(playing ? "IconPauseFill" : "IconPlayFill");
        PlayText.Text = playing ? Loc.T(full.IsLoading ? "detail.loading" : "player.pause") : Loc.T("library.play_full");
        PreviewTrack.Visibility = mine ? Visibility.Visible : Visibility.Hidden;
        PreviewBar.Width = PreviewTrack.Width * (mine && full.Duration > 0 ? Math.Clamp(full.Position / full.Duration, 0, 1) : 0);
        if (StatusText.Text == Loc.T("detail.preview_unavailable")) StatusText.Text = "";
    }

    /// <summary>The installed app a platform button opens ("Spotify", "Cider"…), or null when it opens in the browser.</summary>
    private string? AppNameFor(string platform)
    {
        if (!App.Current.Services.GetRequiredService<SettingsService>().GetSettings().General.OpenInApps) return null;
        return platform switch
        {
            "Spotify" when Shell.HasHandler("spotify") => "Spotify",
            "Deezer" when Shell.HasHandler("deezer") => "Deezer",
            "Apple Music" when Shell.HasAppleMusic => "Apple Music",
            _ => null
        };
    }

    /// <summary>Saves the song as a music file in Documents\Shazim (or shows it when already saved).</summary>
    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_track is not { } t || sender is not FrameworkElement b) return;
        if (MusicDownloadService.Existing(t) is { } done)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + done + "\""); } catch { }
            return;
        }
        DownloadButton.IsEnabled = false;
        PlaylistMenu.Flash(b, Loc.T("detail.downloading"));
        var file = await App.Current.Services.GetRequiredService<MusicDownloadService>().SaveAsync(t);
        DownloadButton.IsEnabled = true;
        PlaylistMenu.Flash(b, file != null ? Loc.T("detail.downloaded") : Loc.T("detail.download_failed"));
        UpdateDownloadButton();
    }

    private void UpdateDownloadButton()
    {
        if (_track == null) return;
        bool saved = MusicDownloadService.Existing(_track) != null;
        DownloadButton.ToolTip = Loc.T(saved ? "detail.downloaded_show" : "detail.download");
        DownloadButton.Foreground = (Brush)FindResource(saved ? "WaveBrush" : "MistBrush");
    }

    private void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_track != null && sender is FrameworkElement b) PlaylistMenu.Open(b, _track);
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_track == null) return;
        if (Full.Current?.Id == _track.Id) Full.TogglePlay();
        else Full.PlayList(new[] { _track });
    }

    // ===== Actions =====

    private async void Fav_Click(object sender, RoutedEventArgs e)
    {
        if (_track == null) return;
        _track.IsFavorite = await _library.ToggleFavoriteAsync(_track.Id);
        FavButton.IsChecked = _track.IsFavorite;
        StatusText.Text = Loc.T(_track.IsFavorite ? "detail.fav_added" : "detail.fav_removed");
    }

    /// <summary>Makes the share image (cover, title, artist, sung or chorus line), copies it and saves it in Pictures\Shazim.</summary>
    private async void ShareImage_Click(object sender, RoutedEventArgs e)
    {
        if (_track is not { } track || sender is not Button button) return;
        button.IsEnabled = false;
        StatusText.Text = Loc.T("share.making");
        try
        {
            var quote = Core.Social.ShareCardText.PickLine(_lyrics, _currentLine);
            var http = App.Current.Services.GetRequiredService<Core.Interfaces.IAppHttpClientFactory>();
            var card = await ShareCard.RenderAsync(track, quote, http);
            if (_track?.Id != track.Id) return;
            var file = ShareCard.Save(card, track);
            bool copied = true;
            try { Clipboard.SetImage(card); } catch { copied = false; }
            StatusText.Text = Loc.F(copied ? "share.done" : "share.saved_only", System.IO.Path.GetFileName(file));
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\""); } catch { }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = Loc.T("share.failed");
        }
        finally { button.IsEnabled = true; }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_track == null) return;
        try
        {
            Clipboard.SetText($"{_track.DisplayArtist} – {_track.DisplayTitle}");
            StatusText.Text = Loc.T("detail.copied");
        }
        catch
        {
            StatusText.Text = Loc.T("detail.clipboard_busy");
        }
    }

    private void Shazam_Click(object sender, RoutedEventArgs e) => Shell.Open(_track?.FindLink("Shazam"));

    private void Artist_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_track is { Artist.Length: > 0 } t) App.Current.ShowArtist(t.Artist);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_track == null) return;
        var answer = MessageBox.Show(Window.GetWindow(this)!,
            Loc.F("detail.delete_confirm", _track.DisplayTitle),
            Loc.T("detail.delete_title"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        if (_player.TrackId == _track.Id) _player.Stop();
        await _library.DeleteTrackAsync(_track.Id);
        Deleted?.Invoke(this, EventArgs.Empty);
    }
}
