using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Shazim.App.Infrastructure;
using Shazim.App.Services;
using Shazim.Core.Lyrics;
using Shazim.Core.Models;

namespace Shazim.App;

/// <summary>
/// Karaoke on the whole screen: blurred artwork, the line being sung in big letters filling word by
/// word, the line before and the two after. Esc closes, Space pauses, ← → move the lyrics by half seconds.
/// </summary>
public sealed class KaraokeWindow : Window
{
    private readonly LyricsClock _clock;
    private readonly PlayerService _player;
    private readonly NowPlayingService _now;
    private readonly double _scale;
    private readonly Border _backdrop = new() { Margin = new Thickness(-80), Opacity = 0.6, Effect = new BlurEffect { Radius = 80, RenderingBias = RenderingBias.Performance } };
    private readonly TextBlock _title = new() { FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _artist = new() { FontSize = 17, Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _prev, _current, _next1, _next2;
    private readonly TextBlock _waiting;
    private readonly TextBlock _offset;
    private readonly List<(GradientStop A, GradientStop B, TimeSpan Start, TimeSpan Length)> _fills = new();
    private string? _trackId;
    private TrackLyrics? _lyrics;
    private int _shown = -2;

    public KaraokeWindow(LyricsClock clock, PlayerService player, NowPlayingService now, double scale)
    {
        _clock = clock;
        _player = player;
        _now = now;
        _scale = scale;
        Title = Loc.T("karaoke.title");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = Cursors.None;

        TextBlock Line(double size, double opacity, FontWeight weight)
        {
            var t = new TextBlock
            {
                FontSize = size * scale, Opacity = opacity, FontWeight = weight, Foreground = Brushes.White, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10),
                Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = 0.8, Color = Colors.Black }
            };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
            return t;
        }
        _prev = Line(30, 0.35, FontWeights.SemiBold);
        _current = Line(58, 1, FontWeights.Bold);
        _next1 = Line(34, 0.6, FontWeights.SemiBold);
        _next2 = Line(30, 0.35, FontWeights.SemiBold);
        _waiting = Line(30, 0.7, FontWeights.SemiBold);
        _waiting.Text = Loc.T("karaoke.waiting");
        _offset = new TextBlock { FontSize = 14, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), HorizontalAlignment = HorizontalAlignment.Right };

        var lyrics = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(80, 0, 80, 0), Children = { _prev, _current, _next1, _next2, _waiting } };
        var head = new StackPanel { Margin = new Thickness(56, 40, 56, 0), VerticalAlignment = VerticalAlignment.Top, Children = { _title, _artist } };
        var hint = new TextBlock
        {
            Text = Loc.T("karaoke.keys"), FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(56, 0, 0, 32)
        };
        var offsetBox = new Border { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 56, 32), Child = _offset };
        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
        Content = new Grid { ClipToBounds = true, Children = { _backdrop, shade, head, lyrics, hint, offsetBox } };

        KeyDown += OnKey;
        MouseDoubleClick += (_, _) => Close();
        MouseMove += (_, _) => Cursor = null; // the pointer comes back when moved
        Loaded += (_, _) => CompositionTarget.Rendering += OnRendering;
        Closed += (_, _) => CompositionTarget.Rendering -= OnRendering;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Space: _player.TogglePlay(); break;
            case Key.Left: Nudge(-LyricsOffsets.Step); break;
            case Key.Right: Nudge(LyricsOffsets.Step); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Nudge(double seconds)
    {
        if (_clock.Now() is not { } m) return;
        _now.AddNudge(seconds, m.Track);
        _shown = -2;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var moment = _clock.Now();
        if (moment is not { } m)
        {
            SetVisible(false);
            return;
        }
        if (_trackId != m.Track.Id || !ReferenceEquals(_lyrics, m.Lyrics)) ShowTrack(m.Track, m.Lyrics);
        SetVisible(true);
        int i = m.Lyrics.IndexAt(m.Position);
        if (i != _shown)
        {
            _shown = i;
            var lines = m.Lyrics.Lines;
            string Text(int k) => k >= 0 && k < lines.Count ? (lines[k].Text.Length > 0 ? lines[k].Text : "♪") : "";
            _prev.Text = Text(i - 1);
            _next1.Text = Text(i + 1);
            _next2.Text = Text(i + 2);
            PrepareCurrent(lines, i);
            LyricFx.Enter(_current, 0.92, 18);
            var offset = _now.NudgeFor(m.Track);
            _offset.Text = Math.Abs(offset) < 0.05 ? "" : Loc.F("lyrics.nudge", offset.ToString("+0.0;-0.0;0", Loc.Instance.Culture));
        }
        foreach (var f in _fills)
        {
            double p = f.Length.TotalSeconds <= 0 ? 1 : Math.Clamp((m.Position - f.Start).TotalSeconds / f.Length.TotalSeconds, 0, 1);
            f.A.Offset = p;
            f.B.Offset = p >= 1 ? 1 : Math.Min(1, p + 0.06);
        }
    }

    private void SetVisible(bool lyrics)
    {
        var v = lyrics ? Visibility.Visible : Visibility.Collapsed;
        _prev.Visibility = _current.Visibility = _next1.Visibility = _next2.Visibility = v;
        _waiting.Visibility = lyrics ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowTrack(Track track, TrackLyrics lyrics)
    {
        _trackId = track.Id;
        _lyrics = lyrics;
        _shown = -2;
        _title.Text = track.DisplayTitle;
        _artist.Text = track.DisplayArtist;
        var art = track.HasArtwork
            ? (ImageSource?)new ArtworkConverter().Convert(track.AlbumArtUrl, typeof(ImageSource), "600", System.Globalization.CultureInfo.InvariantCulture)
            : null;
        _backdrop.Background = art != null ? new ImageBrush(art) { Stretch = Stretch.UniformToFill } : null;
    }

    /// <summary>The sung line: one sweep per word when the lyrics time words, else one for the line.</summary>
    private void PrepareCurrent(IReadOnlyList<LyricLine> lines, int i)
    {
        _fills.Clear();
        _current.Inlines.Clear();
        if (i < 0 || i >= lines.Count) { _current.Text = "♪"; _current.Foreground = Brushes.White; return; }
        var sung = (TryFindResource("SignalColor") as Color?) ?? Color.FromRgb(0xFF, 0x4F, 0x7E);
        var rest = Colors.White;
        (LinearGradientBrush, GradientStop, GradientStop) Sweep()
        {
            var a = new GradientStop(sung, 0);
            var b = new GradientStop(rest, 0);
            return (new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0), GradientStops = { new GradientStop(sung, 0), a, b, new GradientStop(rest, 1) } }, a, b);
        }
        if (lines[i].Words is { Count: > 0 } words)
        {
            _current.Foreground = Brushes.White;
            foreach (var w in words)
            {
                var (brush, a, b) = Sweep();
                _current.Inlines.Add(new System.Windows.Documents.Run(w.Text) { Foreground = brush });
                _fills.Add((a, b, w.Start, w.Duration));
            }
        }
        else
        {
            _current.Text = lines[i].Text.Length > 0 ? lines[i].Text : "♪";
            var (brush, a, b) = Sweep();
            _current.Foreground = brush;
            var next = i + 1 < lines.Count ? lines[i + 1].Time : lines[i].Time + TimeSpan.FromSeconds(4);
            var len = next - lines[i].Time;
            _fills.Add((a, b, lines[i].Time, len < TimeSpan.FromSeconds(0.5) ? TimeSpan.FromSeconds(0.5) : len > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : len));
        }
    }
}
