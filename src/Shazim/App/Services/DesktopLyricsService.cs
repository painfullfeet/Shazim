using System.Windows.Threading;
using Shazim.Core.Lyrics;
using Shazim.Core.Models;

namespace Shazim.App.Services;

/// <summary>
/// "Lyrics on the desktop": keeps <see cref="DesktopLyricsWindow"/> open while the setting is on and
/// feeds it the line being sung, from Shazim's player (full songs) or else from the last Shazam. UI thread.
/// </summary>
public sealed class DesktopLyricsService
{
    private readonly SettingsService _settings;
    private readonly PlayerService _player;
    private readonly NowPlayingService _now;
    private readonly LyricsService _lyrics;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private DesktopLyricsWindow? _window;
    private string? _lyricsFor;
    private TrackLyrics? _playerLyrics;
    private double _anchorPos;
    private long _anchorTicks;

    public DesktopLyricsService(SettingsService settings, PlayerService player, NowPlayingService now, LyricsService lyrics)
    {
        _settings = settings;
        _player = player;
        _now = now;
        _lyrics = lyrics;
        _tick.Tick += (_, _) => Update();
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.Position) or nameof(PlayerService.IsPlaying))
            {
                _anchorPos = _player.Position;
                _anchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        };
        _settings.Saved += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Apply);
    }

    public bool IsOn => _settings.GetSettings().Lyrics.Desktop;

    /// <summary>Turns the desktop lyrics on or off (tray menu, settings).</summary>
    public void Toggle()
    {
        _settings.GetSettings().Lyrics.Desktop = !IsOn;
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

    private bool PlayerFollows => _player.Current != null && _player.Mode is PlayerMode.Video or PlayerMode.Local && !_player.IsRadio;

    private void Update()
    {
        if (_window == null) return;
        var (now, next) = CurrentLines();
        if (now.Length == 0 && next.Length == 0) { if (_window.IsVisible) _window.Hide(); return; }
        if (!_window.IsVisible) _window.Show();
        _window.Show(now, next, Infrastructure.LyricsLook.Scale(_settings.GetSettings().Lyrics.Size));
    }

    private (string Now, string Next) CurrentLines()
    {
        if (PlayerFollows && _player.Current is { } track)
        {
            if (_lyricsFor != track.Id) _ = LoadAsync(track);
            if (_playerLyrics is not { IsSynced: true } l || !_player.IsPlaying && _anchorPos <= 0) return ("", "");
            double pos = _anchorPos;
            if (_player.IsPlaying && !_player.IsLoading)
                pos += Math.Min(1.0, (System.Diagnostics.Stopwatch.GetTimestamp() - _anchorTicks) / (double)System.Diagnostics.Stopwatch.Frequency);
            return Lines(l, l.IndexAt(TimeSpan.FromSeconds(Math.Max(0, pos + 0.08 + _now.NudgeFor(track)))));
        }
        if (_now.Lyrics is { IsSynced: true } shazam && _now.Track != null && _now.IsLive(_now.Track.Id, DateTime.UtcNow))
            return Lines(shazam, _now.CurrentLine(DateTime.UtcNow));
        return ("", "");
    }

    private static (string, string) Lines(TrackLyrics l, int i)
    {
        string Line(int k) => k >= 0 && k < l.Lines.Count ? (l.Lines[k].Text.Length > 0 ? l.Lines[k].Text : "♪") : "";
        return (i < 0 ? "♪" : Line(i), Line(i + 1));
    }

    private async Task LoadAsync(Track track)
    {
        _lyricsFor = track.Id;
        _playerLyrics = null;
        TrackLyrics? lyrics = null;
        try { lyrics = await _lyrics.GetAsync(track); } catch (Exception) { }
        if (_lyricsFor == track.Id) _playerLyrics = lyrics;
    }
}
