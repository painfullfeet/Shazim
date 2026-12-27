using Shazim.Core.Logging;
using Shazim.Core.Models;
using Shazim.Core.Podcasts;

namespace Kelzik;

/// <summary>What plays sound natively (Android's player; a clock in the Dev host).</summary>
public interface IAudioEngine
{
    event Action? Ended;
    event Action? Failed;
    /// <summary>Waiting for data (true), or playing or paused (false).</summary>
    event Action<bool>? Waiting;
    /// <summary>The phone paused or resumed by itself: a call, headphones unplugged.</summary>
    event Action<bool>? Interrupted;
    double Position { get; }
    double Duration { get; }
    void Play(string source, double startAt, double speed);
    void Pause();
    void Resume();
    void Seek(double seconds);
    void SetSpeed(double speed);
    /// <summary>1 is the phone's own volume.</summary>
    void SetVolume(double volume);
    void Stop();
}

public enum PlayKind { None, Podcast, Radio, Preview, Music }

/// <summary>
/// Podcasts, radios, previews, free music and the user's own files: they keep playing with the screen off. Whole songs are played by YouTube's own
/// player in the page instead. Main thread only.
/// </summary>
public sealed class Playback
{
    public const int Back = 15, Forward = 30;
    private readonly IAudioEngine _engine;
    private readonly PodcastService _podcasts;
    private DateTime _saved;
    private string _source = "";

    public Playback(IAudioEngine engine, PodcastService podcasts)
    {
        _engine = engine;
        _podcasts = podcasts;
        engine.Waiting += w => { IsWaiting = w; if (!w) _failures = 0; Changed?.Invoke(); };
        engine.Interrupted += playing => { IsPlaying = playing; KeepPlace(); Changed?.Invoke(); };
        engine.Failed += () =>
        {
            // One song missing must not end the music in a pocket; three in a row is the network.
            if (Kind == PlayKind.Music && HasNext && ++_failures < 3) { Next(1); return; }
            IsPlaying = IsWaiting = false;
            HasFailed = true;
            Changed?.Invoke();
        };
        engine.Ended += () =>
        {
            if (Kind == PlayKind.Podcast) _podcasts.SetDone(Current!.Id, true);
            if (Kind == PlayKind.Music && HasNext) { Next(1); return; }
            Close(save: false);
        };
    }

    public event Action? Changed;
    public PlayKind Kind { get; private set; }
    public Track? Current { get; private set; }
    public PodcastShow? Show { get; private set; }
    public PodcastEpisode? Episode { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsWaiting { get; private set; }
    public bool HasFailed { get; private set; }
    public double Position => _engine.Position;
    public double Duration => _engine.Duration > 0 ? _engine.Duration : Episode?.DurationSeconds ?? 0;
    public double Speed => Kind == PlayKind.Podcast ? _podcasts.Speed : 1;

    public void PlayEpisode(PodcastShow show, PodcastEpisode episode)
    {
        KeepPlace();
        var state = _podcasts.Remember(show, episode);
        (Show, Episode) = (show, episode);
        Start(PlayKind.Podcast, state.ToTrack(), _podcasts.FileOf(state) ?? episode.AudioUrl, state.Done ? 0 : state.Position);
    }

    // ===== Whole songs, one after the other =====

    private List<Track> _list = new();
    private int _at, _failures;
    /// <summary>The song's file on the phone, or null to stream it.</summary>
    public Func<Track, string?> FileOf { get; set; } = _ => null;
    public bool HasNext => Kind == PlayKind.Music && _at + 1 < _list.Count;
    public bool HasPrevious => Kind == PlayKind.Music && _at > 0;

    public void PlayMusic(List<Track> list, int at)
    {
        if (list.Count == 0) return;
        KeepPlace();
        (Show, Episode, _list, _at) = (null, null, list, Math.Clamp(at, 0, list.Count - 1));
        var t = _list[_at];
        Start(PlayKind.Music, t, FileOf(t) ?? t.PreviewUrl, 0);
    }

    /// <summary>The next song (1) or the one before (-1); back to the start of this one when it has played a few seconds.</summary>
    public void Next(int by)
    {
        if (Kind != PlayKind.Music) return;
        if (by < 0 && (Position > 5 || !HasPrevious)) { Seek(0); return; }
        if (by > 0 && !HasNext) return;
        PlayMusic(_list, _at + by);
    }

    // ===== Sleep timer =====

    private const int Fade = 20;
    /// <summary>When the sound stops, after fading for its last seconds.</summary>
    public DateTime? SleepAt { get; private set; }

    public void Sleep(double minutes)
    {
        SleepAt = minutes > 0 ? DateTime.UtcNow.AddMinutes(minutes) : null;
        _engine.SetVolume(1);
        Changed?.Invoke();
    }

    public void PlayStream(PlayKind kind, Track track, string url)
    {
        KeepPlace();
        (Show, Episode) = (null, null);
        Start(kind, track, url, 0);
    }

    private void Start(PlayKind kind, Track track, string source, double at)
    {
        (Kind, Current, IsPlaying, IsWaiting, HasFailed, _saved) = (kind, track, true, true, false, DateTime.UtcNow);
        _source = source;
        if (SleepAt < DateTime.UtcNow) SleepAt = null; // it went off while nothing played
        _engine.Play(source, at, Speed);
        Changed?.Invoke();
    }

    public void Toggle()
    {
        if (Current == null) return;
        if (HasFailed) { if (Episode != null) PlayEpisode(Show!, Episode); else Start(Kind, Current, _source, 0); return; }
        IsPlaying = !IsPlaying; // before the engine, which may refuse at once (a call)
        if (IsPlaying) _engine.Resume(); else { _engine.Pause(); KeepPlace(); }
        Changed?.Invoke();
    }

    public void Seek(double seconds)
    {
        if (Kind is PlayKind.None or PlayKind.Radio) return;
        _engine.Seek(Math.Clamp(seconds, 0, Math.Max(0, Duration > 0 ? Duration - 1 : seconds)));
        Changed?.Invoke();
    }

    public void Skip(double seconds) => Seek(Position + seconds);

    public void SetSpeed(double speed)
    {
        _podcasts.Speed = speed;
        if (Kind == PlayKind.Podcast) _engine.SetSpeed(speed);
        Changed?.Invoke();
    }

    public void Close() => Close(save: true);

    private void Close(bool save)
    {
        if (save) KeepPlace();
        _engine.Stop();
        (Kind, Current, Show, Episode, IsPlaying, IsWaiting, HasFailed) = (PlayKind.None, null, null, null, false, false, false);
        Changed?.Invoke();
    }

    /// <summary>Called every second or so while something plays: saves the place every 15 seconds, and looks at the sleep timer.</summary>
    public void Tick()
    {
        if (IsPlaying && DateTime.UtcNow - _saved > TimeSpan.FromSeconds(15)) KeepPlace();
        if (SleepAt is not { } at || !IsPlaying) return;
        double left = (at - DateTime.UtcNow).TotalSeconds;
        if (left > 0) { if (left < Fade) _engine.SetVolume(left / Fade); return; }
        SleepAt = null;
        Toggle();
        _engine.SetVolume(1);
    }

    public void KeepPlace()
    {
        _saved = DateTime.UtcNow;
        if (Kind == PlayKind.Podcast && !HasFailed && Position > 0) _podcasts.SavePosition(Current!.Id, Position, Duration);
    }
}
