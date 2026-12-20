using System.Windows.Threading;
using Shazim.Core.Lyrics;

namespace Shazim.App.Services;

/// <summary>
/// "Lyrics on the desktop": keeps <see cref="DesktopLyricsWindow"/> open while the setting is on and
/// feeds it the line being sung, from Shazim's player (full songs) or else from the last Shazam. UI thread.
/// </summary>
public sealed class DesktopLyricsService
{
    private readonly SettingsService _settings;
    private readonly LyricsClock _clock;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private DesktopLyricsWindow? _window;

    public DesktopLyricsService(SettingsService settings, LyricsClock clock)
    {
        _settings = settings;
        _clock = clock;
        _tick.Tick += (_, _) => Update();
        _settings.Saved += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Apply);
    }

    public bool IsOn => _settings.GetSettings().Lyrics.Desktop;

    /// <summary>Turns the desktop lyrics on or off (tray menu, settings).</summary>
    public void Toggle()
    {
        var l = _settings.GetSettings().Lyrics;
        l.Desktop = !IsOn;
        if (l.Desktop) l.Enabled = true; // the overlay shows nothing while lyrics are off
        _settings.Save(); // Saved → Apply
    }

    /// <summary>Opens or closes the window to match the setting.</summary>
    public void Apply()
    {
        if (IsOn && _settings.GetSettings().Lyrics.Enabled)
        {
            _window ??= new DesktopLyricsWindow();
            _tick.Start();
            Update();
        }
        else
        {
            _tick.Stop();
            _window?.Close();
            _window = null;
        }
    }

    private void Update()
    {
        if (_window == null) return;
        var (now, next) = _clock.Now() is { } m ? Lines(m.Lyrics, m.Lyrics.IndexAt(m.Position)) : ("", "");
        if (now.Length == 0 && next.Length == 0) { if (_window.IsVisible) _window.Hide(); return; }
        if (!_window.IsVisible) _window.Show();
        _window.Show(now, next, Infrastructure.LyricsLook.Scale(_settings.GetSettings().Lyrics.Size));
    }

    private static (string, string) Lines(TrackLyrics l, int i)
    {
        string Line(int k) => k >= 0 && k < l.Lines.Count ? (l.Lines[k].Text.Length > 0 ? l.Lines[k].Text : "♪") : "";
        return (i < 0 ? "♪" : Line(i), Line(i + 1));
    }
}
