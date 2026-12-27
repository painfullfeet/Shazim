using Shazim.Core.Lyrics;
using Shazim.Core.Models;

namespace Shazim.App.Services;

/// <summary>
/// The song being sung right now and where it is, for views outside the main window (desktop lyrics,
/// karaoke): Shazim's player when it plays a full song, else the last Shazam while it lasts. UI thread.
/// </summary>
public sealed class LyricsClock
{
    private readonly PlayerService _player;
    private readonly NowPlayingService _now;
    private readonly LyricsService _lyrics;
    private string? _lyricsFor;
    private long _retryAt;
    private TrackLyrics? _playerLyrics;
    private double _anchorPos;
    private long _anchorTicks;

    public LyricsClock(PlayerService player, NowPlayingService now, LyricsService lyrics)
    {
        _player = player;
        _now = now;
        _lyrics = lyrics;
        _now.OnClip = t => t != null && t.Id == _player.Current?.Id && _player.HasOwnTiming;
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.Position) or nameof(PlayerService.IsPlaying))
            {
                _anchorPos = _player.Position;
                _anchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        };
        _now.LyricsReplaced += (_, t) => { if (t.Id == _lyricsFor) _lyricsFor = null; };
    }

    /// <summary>Raised when the lyrics of the player's song arrived (or changed).</summary>
    public event EventHandler? LyricsChanged;

    public readonly record struct Moment(Track Track, TrackLyrics Lyrics, TimeSpan Position, bool FromPlayer);

    /// <summary>
    /// Whether the song's lyrics can follow what plays: not on a clip longer than its song, until the user has set
    /// them on a line.
    /// </summary>
    public bool Fits => !_player.HasOwnTiming || _now.NudgeFor(_player.Current) != 0;

    private bool PlayerFollows => _player.Current != null && _player.Mode is PlayerMode.Video or PlayerMode.Local or PlayerMode.Deezer && !_player.IsRadio;

    /// <summary>The synced lyrics being sung and the position in the song (offset included), or null.</summary>
    public Moment? Now()
    {
        if (PlayerFollows && _player.Current is { } track)
        {
            if (_lyricsFor != track.Id && Environment.TickCount64 >= _retryAt) _ = LoadAsync(track);
            if (_playerLyrics is not { IsSynced: true } l || !Fits) return null;
            double pos = _anchorPos;
            if (_player.IsPlaying && !_player.IsLoading)
                pos += Math.Min(1.0, (System.Diagnostics.Stopwatch.GetTimestamp() - _anchorTicks) / (double)System.Diagnostics.Stopwatch.Frequency);
            return new Moment(track, l, TimeSpan.FromSeconds(Math.Max(0, pos + 0.08 + _now.NudgeFor(track))), true);
        }
        if (_now.Lyrics is { IsSynced: true } shazam && _now.Track is { } t && _now.IsLive(t.Id, DateTime.UtcNow) && _now.Position(DateTime.UtcNow) is { } p)
            return new Moment(t, shazam, p, false);
        return null;
    }

    private async Task LoadAsync(Track track)
    {
        _lyricsFor = track.Id;
        _playerLyrics = null;
        TrackLyrics? lyrics = null;
        try { lyrics = await _lyrics.GetAsync(track); } catch (Exception) { }
        if (_lyricsFor != track.Id) return;
        // Nothing (network trouble): try again in 15 s rather than never for this song.
        if (lyrics == null) { _lyricsFor = null; _retryAt = Environment.TickCount64 + 15_000; return; }
        _playerLyrics = lyrics;
        LyricsChanged?.Invoke(this, EventArgs.Empty);
    }
}
