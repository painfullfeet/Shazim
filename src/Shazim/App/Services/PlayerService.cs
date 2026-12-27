using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Infrastructure;
using Shazim.App.Views;
using Shazim.Core.Models;
using Shazim.Core.Player;
using Shazim.Core.Podcasts;
using Shazim.Core.Services;
using Shazim.Core.Video;

namespace Shazim.App.Services;

public enum PlayerMode { None, Video, Preview, Local, Deezer, Podcast }

/// <summary>
/// The bottom player: a queue of tracks played in full through the official YouTube player,
/// or as their 30-second preview when no video can be used. One instance for the whole app; UI thread only.
/// </summary>
public sealed class PlayerService : ObservableObject
{
    private static readonly Core.Logging.ILogger<PlayerService> Log = new Core.Services.FileLogger<PlayerService>();
    private readonly PlayQueue _queue = new();
    private readonly PreviewPlayer _preview;
    private readonly YouTubeVideoService _videos;
    private readonly LibraryService _library;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _previewClock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private YouTubeHost? _host;
    private int _generation;
    private List<VideoCandidate> _tries = new();
    private int _tryIndex;
    private bool _ownsPreview;

    private Track? _current;
    private PlayerMode _mode;
    private bool _isPlaying, _isLoading, _isExpanded;
    private double _position, _duration;
    private string _notice = "";
    private VideoLookup? _lookup;

    private readonly Core.Catalog.CatalogSearchService _catalog;
    private (string TrackId, VideoLookup Lookup)? _prefetched;
    private bool _prefetching;

    private readonly Core.Local.LocalMusicLibrary _local;
    private readonly TrackExtrasService _deezer;
    private readonly LocalAudioEngine _engine = new();
    private readonly SuggestionService _suggestions;
    private readonly YtDlpService _ytdlp;
    private Core.Local.LocalFile? _localFile;
    private DateTime _deezerStartUtc;
    private double _deezerElapsed;
    private string _sourceLabel = "";
    private readonly AudioCacheService _cache;
    private readonly ListeningLog _listens;
    private readonly DispatcherTimer _listenClock = new() { Interval = TimeSpan.FromSeconds(1) };
    private double _listenedSeconds;
    private string _listenSource = "";

    /// <summary>Saves how long the current song was listened to (statistics). Called when it changes and on exit.</summary>
    public void FlushListen()
    {
        if (_current is { } t && _listenedSeconds >= 10) _listens.Add(ListeningLog.From(t, _listenSource, _listenedSeconds));
        _listenedSeconds = 0;
    }

    /// <summary>Candidates ("not the right video?") for a song played from the cache, without playing anything.</summary>
    private async Task LoadCandidatesAsync(Track track, int generation)
    {
        try
        {
            var lookup = await _videos.FindAsync(track);
            if (generation != _generation) return;
            _lookup = lookup;
            _tries = lookup.PlayOrder.ToList();
            _tryIndex = 0;
            OnPropertyChanged(nameof(Candidates));
        }
        catch (YouTubeLookupException) { }
    }

    public PlayerService(PreviewPlayer preview, YouTubeVideoService videos, LibraryService library, SettingsService settings,
        Core.Catalog.CatalogSearchService catalog, Core.Local.LocalMusicLibrary local, TrackExtrasService deezer,
        SuggestionService suggestions, YtDlpService ytdlp, AudioCacheService cache, ListeningLog listens, PodcastService podcasts, Core.Catalog.SimilarSongs similar)
    {
        _similar = similar;
        _podcasts = podcasts;
        _podcasts.ShowsChanged += OnShowsChanged;
        _cache = cache;
        _listens = listens;
        _listenClock.Tick += (_, _) =>
        {
            if (IsPodcast) { KeepPlace(); return; } // the statistics are about music
            if (_isPlaying && !_isLoading && _current != null) _listenedSeconds += 1;
        };
        _listenClock.Start();
        _preview = preview;
        _videos = videos;
        _library = library;
        _settings = settings;
        _catalog = catalog;
        _local = local;
        _deezer = deezer;
        _suggestions = suggestions;
        _ytdlp = ytdlp;
        var p = settings.GetSettings().Player;
        _queue.Shuffle = p.Shuffle;
        _queue.Repeat = p.Repeat switch { "all" => RepeatMode.All, "one" => RepeatMode.One, _ => RepeatMode.Off };
        ApplyAudioSettings();
        settings.Saved += (_, _) => Application.Current?.Dispatcher.BeginInvoke(ApplyAudioSettings);
        _engine.Interrupted += OnStreamInterrupted;
        _engine.Ended += () => { if (_mode == PlayerMode.Local) Next(auto: true); };

        _podcast.Loading += waiting => { if (_mode == PlayerMode.Podcast) IsLoading = waiting; };
        _podcast.Ended += OnEpisodeEnded;
        _podcast.Failed += OnEpisodeFailed;

        _preview.Finished += (_, _) => { if (_ownsPreview && _mode == PlayerMode.Preview) Next(auto: true); };
        _preview.PropertyChanged += OnPreviewChanged;
        _previewClock.Tick += (_, _) =>
        {
            switch (_mode)
            {
                case PlayerMode.Preview when _ownsPreview:
                    Duration = _preview.DurationSeconds;
                    Position = _preview.PositionSeconds;
                    CheckHalfway();
                    break;
                case PlayerMode.Local:
                    // Streams: the decoder's own length estimate can be a few seconds off, trust yt-dlp's.
                    Duration = IsRadio ? 0 : _knownDuration > 0 ? _knownDuration : _engine.Duration;
                    Position = _duration > 0 ? Math.Min(_engine.Position, _duration) : _engine.Position;
                    CheckHalfway();
                    MaybeTransitionLocal();
                    break;
                case PlayerMode.Podcast:
                    if (_podcast.Duration > 0) Duration = _podcast.Duration;
                    if (!_isLoading) Position = _podcast.Position;
                    break;
                case PlayerMode.Deezer when _isPlaying:
                    // The Deezer widget cannot be driven: follow the clock and move on at the end.
                    Position = _deezerElapsed + (DateTime.UtcNow - _deezerStartUtc).TotalSeconds;
                    if (_duration > 0 && _position >= _duration + 1.5) Next(auto: true);
                    break;
            }
        };
        _library.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(RefreshFavorite);
        PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Duration) or nameof(IsLoading)) TryResumeSeek(); };
    }

    // ===== Pick up where the last session stopped =====

    /// <summary>Where the song must start: the last session's place, or a jump made before the sound was there.</summary>
    private double _resumeAt;
    private string? _resumeTrackId;

    /// <summary>Saves the song playing, its position and the queue (called on exit and when the song changes).</summary>
    public void SaveSession()
    {
        var p = _settings.GetSettings().Player;
        if (IsPodcast) { KeepPlace(now: true); return; } // each episode keeps its own place
        if (!p.ResumeOnStart || IsRadio) { if (!IsRadio) PlayerSession.Save(null, PlayerSession.DefaultFile); return; }
        // Near the end: next time, start the song again rather than resume its last seconds.
        double pos = _resumeTrackId == _current?.Id && _resumeAt > 0 ? _resumeAt : _position;
        if (_duration > 0 && pos > _duration - 8) pos = 0;
        PlayerSession.Save(PlayerSession.From(_current, _queue.Upcoming, pos, DateTime.UtcNow), PlayerSession.DefaultFile);
    }

    /// <summary>Shows the last session's song in the player, paused at its position; Play resumes there.</summary>
    public void RestoreSession()
    {
        if (!_settings.GetSettings().Player.ResumeOnStart || _current != null) return;
        if (PlayerSession.Load(PlayerSession.DefaultFile, DateTime.UtcNow, TimeSpan.FromDays(30)) is not { } session) return;
        var shuffle = _queue.Shuffle;
        _queue.Shuffle = false; // keep the saved order; shuffle again afterwards if it was on
        var first = _queue.Set(session.Tracks, 0);
        _queue.Shuffle = shuffle;
        if (first == null) return;
        Mode = PlayerMode.None;
        Current = first;
        Duration = first.DurationMs > 0 ? first.DurationMs / 1000.0 : 0;
        Position = session.PositionSeconds;
        IsPlaying = false;
        _resumeAt = session.PositionSeconds;
        _resumeTrackId = first.Id;
        OnPropertyChanged(nameof(Upcoming));
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(HasPrevious));
    }

    /// <summary>Once the restored song really plays, jump to where it was.</summary>
    private void TryResumeSeek()
    {
        if (_resumeAt <= 0 || _resumeTrackId == null || _mode == PlayerMode.None || _isLoading || _duration <= 1) return;
        if (_current?.Id != _resumeTrackId) { _resumeAt = 0; _resumeTrackId = null; return; }
        double at = _resumeAt;
        _resumeAt = 0;
        _resumeTrackId = null;
        if (at < _duration - 2) Seek(at / _duration);
    }

    /// <summary>The place kept for <paramref name="track"/> (0: the start). Used once.</summary>
    private double TakeStart(Track track)
    {
        double at = _resumeTrackId == track.Id ? _resumeAt : 0;
        _resumeAt = 0;
        _resumeTrackId = null;
        return at;
    }

    // ===== State =====

    public Track? Current { get => _current; private set { if (!ReferenceEquals(_current, value)) FlushListen(); if (Set(ref _current, value)) { OnPropertyChanged(nameof(HasTrack)); OnPropertyChanged(nameof(IsFavorite)); if (value != null && !Core.Radio.RadioService.IsRadio(value) && !IsPodcast) _suggestions.NotePlayed(value); } } }
    public bool HasTrack => _current != null;
    public PlayerMode Mode { get => _mode; private set { if (Set(ref _mode, value)) { OnPropertyChanged(nameof(IsVideo)); OnPropertyChanged(nameof(ShowsWebPlayer)); } } }
    public bool IsVideo => _mode == PlayerMode.Video;
    /// <summary>The WebView (YouTube video or Deezer widget) must be shown.</summary>
    public bool ShowsWebPlayer => _mode is PlayerMode.Video || (_mode == PlayerMode.Deezer && _isExpanded);
    /// <summary>"YouTube", "Deezer", "FLAC"… shown in the bar.</summary>
    public string SourceLabel { get => _sourceLabel; private set { if (Set(ref _sourceLabel, value) && value.Length > 0) _listenSource = value; } }
    /// <summary>The local file being played (for the settings guide), or null.</summary>
    public Core.Local.LocalFile? LocalFile => _mode == PlayerMode.Local ? _localFile : null;

    /// <summary>Volume, output device and listening mode for files and previews.</summary>
    private void ApplyAudioSettings()
    {
        var p = _settings.GetSettings().Player;
        _engine.SetVolume(_preview.Gain);
        _engine.SetEq(p.Equalizer, p.EqBands);
        _engine.SetDevice(string.IsNullOrEmpty(p.OutputDevice) ? null : p.OutputDevice);
        _podcast.SetVolume(_preview.Gain);
        _podcast.SetDevice(string.IsNullOrEmpty(p.OutputDevice) ? null : p.OutputDevice);
    }
    public bool IsPlaying { get => _isPlaying; private set => Set(ref _isPlaying, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public double Position { get => _position; private set => Set(ref _position, value); }
    public double Duration { get => _duration; private set => Set(ref _duration, value); }
    public bool IsFavorite => _current?.IsFavorite == true;

    /// <summary>Why the track plays as a preview, or why it cannot play (shown under the title).</summary>
    public string Notice { get => _notice; private set => Set(ref _notice, value); }

    /// <summary>Videos found for the current track (for "not the right video?").</summary>
    public IReadOnlyList<VideoCandidate> Candidates => _lookup?.Candidates ?? (IReadOnlyList<VideoCandidate>)Array.Empty<VideoCandidate>();
    public string? CurrentVideoId => _mode == PlayerMode.Video && _tryIndex < _tries.Count ? _tries[_tryIndex].Id : _mode == PlayerMode.Local ? _streamVideoId : null;

    public bool IsExpanded { get => _isExpanded; set { if (Set(ref _isExpanded, value && _current != null)) OnPropertyChanged(nameof(ShowsWebPlayer)); } }

    public bool Shuffle
    {
        get => _queue.Shuffle;
        set
        {
            if (_queue.Shuffle == value) return;
            _queue.Shuffle = value;
            _settings.GetSettings().Player.Shuffle = value;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Upcoming));
        }
    }

    public RepeatMode Repeat
    {
        get => _queue.Repeat;
        set
        {
            if (_queue.Repeat == value) return;
            _queue.Repeat = value;
            _settings.GetSettings().Player.Repeat = value switch { RepeatMode.All => "all", RepeatMode.One => "one", _ => "off" };
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<Track> Upcoming => _queue.Upcoming;
    public bool HasNext => _queue.HasNext;
    public bool HasPrevious => _queue.HasPrevious || _position > 3;

    /// <summary>True while Shazim itself makes sound (Auto Shazim must not identify it).</summary>
    public bool IsAudible => (_isPlaying || _isLoading) && !IsRadio; // a radio is meant to be identified by Auto Shazim
    public bool IsRadio => Core.Radio.RadioService.IsRadio(_current);

    // ===== Video surface =====

    public void Attach(YouTubeHost host)
    {
        _host = host;
        host.StateChanged += OnVideoState;
        host.TimeChanged += (p, d) =>
        {
            if (_mode != PlayerMode.Video || d <= 0) return; // no length yet: nothing plays, keep the place asked
            Duration = d;
            Position = p;
            _videoTickUtc = DateTime.UtcNow;
            CheckHalfway();
            MaybeTransition();
        };
        host.Failed += OnVideoFailed;
    }

    // ===== Commands =====

    /// <summary>Plays a list, starting at <paramref name="start"/>.</summary>
    public void PlayList(IReadOnlyList<Track> tracks, int start = 0)
    {
        if (tracks.Count == 0) return;
        StartTrack(_queue.Set(tracks, start)); // with shuffle on, the clicked track still plays first
        OnPropertyChanged(nameof(Upcoming));
    }

    /// <summary>Plays everything in a random order.</summary>
    public void ShuffleAll(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        Shuffle = true;
        PlayList(tracks, Random.Shared.Next(tracks.Count));
    }

    public void Enqueue(Track track)
    {
        bool wasEmpty = _queue.Count == 0;
        _queue.Enqueue(track);
        if (wasEmpty) StartTrack(_queue.Current);
        OnPropertyChanged(nameof(Upcoming));
        OnPropertyChanged(nameof(HasNext));
    }

    public void TogglePlay()
    {
        if (_current == null) return;
        if (_isPlaying) Pause(); else Resume();
    }

    public void Pause()
    {
        if (IsRadio && _mode == PlayerMode.Local) { _engine.Stop(); IsPlaying = false; return; } // live: resuming restarts the stream
        if (_mode == PlayerMode.Video) _host?.Pause();
        else if (_mode == PlayerMode.Preview && _ownsPreview) _preview.Pause();
        else if (_mode == PlayerMode.Local) _engine.Pause();
        else if (_mode == PlayerMode.Podcast) { _podcast.Pause(); KeepPlace(now: true); }
        else if (_mode == PlayerMode.Deezer)
        {
            _deezerElapsed += (DateTime.UtcNow - _deezerStartUtc).TotalSeconds;
            _host?.StopDeezer();
        }
        IsPlaying = false;
    }

    public void Resume()
    {
        if (_current == null) return;
        if (IsRadio && _radio != null) { PlayRadio(_radio); return; }
        if (_mode == PlayerMode.Video) { _host?.Play(); IsPlaying = true; }
        else if (_mode == PlayerMode.Preview && _ownsPreview && _preview.TrackId == _current.Id) { _preview.Resume(); IsPlaying = true; }
        else if (_mode == PlayerMode.Local && _engine.IsActive) { _engine.Resume(); IsPlaying = true; }
        else if (_mode == PlayerMode.Podcast) { _podcast.Resume(); IsPlaying = true; }
        else StartTrack(_current);
    }

    public void Next(bool auto = false) => Guard(NextAsync(auto), nameof(Next));

    private async Task NextAsync(bool auto)
    {
        if (!auto && IsPodcast) { Skip(PodcastForward); return; }
        var p = _settings.GetSettings().Player;
        if (!auto && p.FadeOnSkip && _mode == PlayerMode.Local && _isPlaying && PeekNext() is { } n && EngineSourceFor(n) is { } src)
        {
            TransitionEngine(n, src, Math.Min(p.CrossfadeSeconds, 2));
            return;
        }
        // "Fade on skip": the Next button crossfades too, when the next video is already known.
        if (!auto && p.FadeOnSkip && _mode == PlayerMode.Video && !_wantClip && _isPlaying && PrefetchedNext() is { } ready && FindLocal(ready.Track) == null)
        {
            Transition(ready, Math.Min(p.CrossfadeSeconds, 2.5));
            return;
        }
        if (auto && StopAfterCurrent)
        {
            // Sleep timer "end of this song": stop here instead of going on.
            StopAfterCurrent = false;
            StopOutputs(); IsPlaying = false; Position = 0;
            StoppedAfterTrack?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (!_queue.HasNext && _queue.Repeat == RepeatMode.Off && p.Autoplay) await AddSimilarAsync();
        var next = _queue.Next(auto);
        if (next == null) { if (auto) { StopOutputs(); IsPlaying = false; Position = 0; } return; }
        StartTrack(next);
        OnPropertyChanged(nameof(Upcoming));
    }

    // ===== Autoplay (∞), crossfade, gapless =====

    public bool Autoplay
    {
        get => _settings.GetSettings().Player.Autoplay;
        set
        {
            var p = _settings.GetSettings().Player;
            if (p.Autoplay == value) return;
            p.Autoplay = value;
            _settings.Save();
            OnPropertyChanged();
            if (value) _ = PrefetchNextAsync();
        }
    }

    public double Speed => IsPodcast ? _podcasts.Speed : _settings.GetSettings().Player.Speed;

    /// <summary>Playback speed of full songs, or of podcasts while one plays (0.5..2): each keeps its own.</summary>
    public void SetSpeed(double speed)
    {
        speed = Math.Round(Math.Clamp(speed, 0.5, 2), 2);
        if (IsPodcast)
        {
            _podcasts.Speed = speed;
            _podcast.SetSpeed(speed);
            OnPropertyChanged(nameof(Speed));
            return;
        }
        _settings.GetSettings().Player.Speed = speed;
        _settings.Save();
        _host?.SetRate(speed);
        OnPropertyChanged(nameof(Speed));
    }

    /// <summary>The list is about to end: adds songs in the same style, of close artists, not already queued.</summary>
    private async Task AddSimilarAsync()
    {
        if (_current is not { } seed) return;
        try
        {
            var known = new HashSet<string>(_queue.Items.Select(Core.Catalog.MusicSearch.Key));
            var picks = await _similar.AfterAsync(seed, known);
            // An artist Deezer does not know: at least the same artist's other songs.
            if (picks.Count == 0) picks = (await _catalog.SearchAsync(TrackExtrasService.MainArtist(seed.Artist))).Where(t => !known.Contains(Core.Catalog.MusicSearch.Key(t))).Take(8).ToList();
            foreach (var t in picks) _queue.Enqueue(t);
            if (picks.Count > 0) { OnPropertyChanged(nameof(Upcoming)); OnPropertyChanged(nameof(HasNext)); }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log.LogInformation("Autoplay: no similar tracks ({Message})", ex.Message);
        }
    }

    private readonly Core.Catalog.SimilarSongs _similar;

    private Track? PeekNext() => _queue.Upcoming.FirstOrDefault() ?? (_queue.Repeat == RepeatMode.All && _queue.Count > 1 ? _queue.Items[0] : null);

    private (Track Track, VideoLookup Lookup, VideoCandidate Video)? PrefetchedNext()
    {
        if (PeekNext() is not { } next || _prefetched is not { } pre || pre.TrackId != next.Id) return null;
        return pre.Lookup.PlayOrder.FirstOrDefault() is { } v ? (next, pre.Lookup, v) : null;
    }

    /// <summary>Finds the next track's video ahead of time, so the crossfade can start on time.</summary>
    /// <summary>Crossfade length: the user's setting, rounded to whole bars when both tempos match (DJ transitions).</summary>
    private double CrossfadeLength(PlayerSettings p)
    {
        if (!p.DjTransitions || _current == null || PeekNext() is not { } next) return p.CrossfadeSeconds;
        return Core.Player.DjTransition.Seconds(p.CrossfadeSeconds, _deezer.Cached(_current)?.Bpm, _deezer.Cached(next)?.Bpm);
    }

    private async Task PrefetchNextAsync()
    {
        if (_prefetching || _current == null) return;
        _prefetching = true;
        try
        {
            if (!_queue.HasNext && _queue.Repeat == RepeatMode.Off && Autoplay) await AddSimilarAsync();
            if (PeekNext() is not { } next || _prefetched?.TrackId == next.Id) return;
            if (_settings.GetSettings().Player is { Crossfade: true, DjTransitions: true })
            {
                // Tempos for the DJ transition (Deezer, cached on disk): fetched now, well before the fade.
                try { await Task.WhenAll(_deezer.GetAsync(_current), _deezer.GetAsync(next)); } catch (Exception) { }
            }
            var lookup = await _videos.FindAsync(next);
            _prefetched = (next.Id, lookup);
            // Ask the next song's audio address now, so it starts (or crossfades) without waiting.
            if (UseStreams && FindLocal(next) == null)
            {
                if (lookup.PlayOrder.FirstOrDefault() is { } v) { if (!_videoOnly.Contains(v.Id)) _ytdlp.Prefetch(v.Id); }
                else _ytdlp.PrefetchSearch(next.Artist, next.Title);
            }
        }
        catch (YouTubeLookupException)
        {
            // Remember the miss (no retry every tick) and let yt-dlp search the next song instead.
            if (PeekNext() is { } next)
            {
                _prefetched = (next.Id, new VideoLookup());
                if (UseStreams && FindLocal(next) == null) _ytdlp.PrefetchSearch(next.Artist, next.Title);
            }
        }
        finally { _prefetching = false; }
    }

    /// <summary>Sleep timer "end of this song": no crossfade into the next one, playback stops at the end.</summary>
    public bool StopAfterCurrent { get; set; }

    /// <summary>Raised when playback stopped because of <see cref="StopAfterCurrent"/>.</summary>
    public event EventHandler? StoppedAfterTrack;

    private void MaybeTransition()
    {
        if (StopAfterCurrent || _wantClip) return;
        if (_mode != PlayerMode.Video || !_isPlaying || _queue.Repeat == RepeatMode.One || _duration < 20) return;
        if (PeekNext() is { } local && FindLocal(local) != null) return; // the user's file plays at the end instead
        var p = _settings.GetSettings().Player;
        double lead = p.Crossfade ? CrossfadeLength(p) : p.Gapless ? 0.35 : -1;
        if (lead <= 0) return;
        double remaining = (_duration - _position) / Math.Max(0.5, p.Speed);
        if (remaining <= lead + 25 && _prefetched?.TrackId != PeekNext()?.Id) _ = PrefetchNextAsync();
        if (remaining > lead) return;
        if (PrefetchedNext() is { } ready) Transition(ready, Math.Max(0.2, Math.Min(lead, remaining)));
    }

    /// <summary>Moves to the next track while the current one fades out (both videos play for a moment).</summary>
    private void Transition((Track Track, VideoLookup Lookup, VideoCandidate Video) next, double seconds)
    {
        if (_queue.Next(auto: false) is not { } t || t.Id != next.Track.Id) { StartTrack(_queue.Current); return; }
        int generation = ++_generation;
        _prefetched = null;
        _lookup = next.Lookup;
        _tries = next.Lookup.PlayOrder.ToList();
        _tryIndex = 0;
        Current = t;
        Position = Duration = 0;
        Notice = "";
        Mode = PlayerMode.Video;
        IsPlaying = true;
        _host?.Fade(next.Video.Id, seconds, VideoVolume);
        OnPropertyChanged(nameof(Candidates));
        OnPropertyChanged(nameof(CurrentVideoId));
        OnPropertyChanged(nameof(Upcoming));
        OnPropertyChanged(nameof(HasNext));
        _ = RefreshLikeAsync(t, generation);
    }

    private async Task RefreshLikeAsync(Track t, int generation)
    {
        if (await _library.FindSameAsync(t) is { } saved && generation == _generation) t.IsFavorite = saved.IsFavorite;
        OnPropertyChanged(nameof(IsFavorite));
    }

    public void Previous()
    {
        if (IsPodcast) { Skip(-PodcastBack); return; }
        // Like any player: first go back to the start of the song.
        if (_position > 3 || !_queue.HasPrevious) { SeekSeconds(0); return; }
        StartTrack(_queue.Previous());
        OnPropertyChanged(nameof(Upcoming));
    }

    public void JumpTo(Track track)
    {
        if (_queue.JumpTo(track) is { } t) { StartTrack(t); OnPropertyChanged(nameof(Upcoming)); }
    }

    public void Seek(double fraction)
    {
        if (_duration <= 0) return;
        SeekSeconds(_duration * Math.Clamp(fraction, 0, 1));
    }

    private void SeekSeconds(double seconds)
    {
        if (_current != null && !IsRadio && (_mode == PlayerMode.None || (_isLoading && _mode is not (PlayerMode.Video or PlayerMode.Podcast))))
        {
            // No sound yet: the song will start there.
            _resumeAt = Math.Max(0.01, seconds); // 0 would mean "nothing asked"
            _resumeTrackId = _current.Id;
        }
        else if (_mode == PlayerMode.Video) _host?.Seek(seconds);
        else if (_mode == PlayerMode.Preview && _preview.DurationSeconds > 0) _preview.Seek(seconds / _preview.DurationSeconds);
        else if (_mode == PlayerMode.Local) _engine.Seek(seconds);
        else if (_mode == PlayerMode.Podcast) _podcast.Seek(seconds);
        else if (_mode == PlayerMode.Deezer) return; // the Deezer widget cannot seek from outside
        Position = seconds;
    }

    /// <summary>Volume shared with previews (0..1, perceptual curve).</summary>
    public void ApplyVolume()
    {
        _host?.SetVolume(VideoVolume);
        _engine.SetVolume(_preview.Gain);
        _podcast.SetVolume(_preview.Gain);
    }
    private int VideoVolume => (int)Math.Round(_preview.Gain * 100);

    /// <summary>Lowers the music to <paramref name="factor"/> of the volume (sleep timer fade); <see cref="ApplyVolume"/> restores it.</summary>
    public void SetFade(double factor)
    {
        factor = Math.Clamp(factor, 0, 1);
        _host?.SetVolume((int)Math.Round(VideoVolume * factor));
        _engine.SetVolume(_preview.Gain * factor);
        _podcast.SetVolume(_preview.Gain * factor);
    }

    public void Stop()
    {
        _generation++;
        StopOutputs();
        IsPlaying = false;
        IsLoading = false;
        IsExpanded = false;
        Mode = PlayerMode.None;
        Current = null;
        Position = Duration = 0;
        Notice = "";
        _queue.Set(Array.Empty<Track>());
        OnPropertyChanged(nameof(Upcoming));
    }

    public async Task ToggleFavoriteAsync()
    {
        if (_current is not { } t) return;
        if (IsRadio && _radio != null)
        {
            _radios.SetFavorite(_radio, !_radios.IsFavorite(_radio.Id));
            t.IsFavorite = _radios.IsFavorite(_radio.Id);
            OnPropertyChanged(nameof(IsFavorite));
            return;
        }
        if (IsPodcast)
        {
            if (_podcasts.Find(t.Id) is not { } e) return;
            _podcasts.SetFollowed(e.Show, !_podcasts.IsFollowed(e.Show)); // OnShowsChanged updates the heart
            return;
        }
        var saved = await _library.LikeAsync(t, !t.IsFavorite);
        if (_current?.Id == t.Id)
        {
            t.IsFavorite = saved.IsFavorite;
            OnPropertyChanged(nameof(IsFavorite));
        }
    }

    /// <summary>"Not the right video?": plays another candidate and remembers the choice.</summary>
    public void ChooseVideo(VideoCandidate video) => Guard(ChooseVideoAsync(video), nameof(ChooseVideo));

    private async Task ChooseVideoAsync(VideoCandidate video)
    {
        if (_current == null || _lookup == null) return;
        _videos.Choose(_current, video.Id);
        if (video.Kind == "clip" || _wantClip)
        {
            _wantClip = video.Kind == "clip";
            OnPropertyChanged(nameof(WantsClip));
            StartTrack(_current);
            return;
        }
        if (_mode == PlayerMode.Local && _streamVideoId != null)
        {
            int g = ++_generation;
            _engine.Stop();
            IsLoading = true;
            if (await PlayStreamAsync(_current, video.Id, g) || g != _generation) return;
        }
        ++_generation; // a stream still being looked up for the other video must not take over
        _bridge = BridgeState.Off;
        _tries = _lookup.PlayOrder.ToList();
        _tryIndex = 0;
        Mode = PlayerMode.Video;
        Notice = "";
        _host?.Load(video.Id, 0, VideoVolume);
        OnPropertyChanged(nameof(CurrentVideoId));
    }

    // ===== Errors =====

    /// <summary>
    /// Runs a fire-and-forget playback step (a button, the end of a song, a Windows media key) and catches what
    /// it throws: a database, network or audio error then stops the player cleanly, with a short notice, instead
    /// of a message box and a player stuck on "loading".
    /// </summary>
    private async void Guard(Task work, string step, bool quiet = false)
    {
        // Each step raises _generation before its first await: this is the attempt the step belongs to.
        int attempt = _generation;
        try { await work; }
        catch (Exception ex)
        {
            Log.LogError(ex, "Player step failed: {Step}", step);
            // A late failure of an older attempt must not stop the song that started since.
            if (quiet || attempt != _generation) return;
            RecoverFromError();
        }
    }

    /// <summary>Back to a calm, paused state; the current song stays shown so Play can try again.</summary>
    internal void RecoverFromError()
    {
        ++_generation; // anything still running for the failed attempt gives up
        _transitioning = false;
        try { StopOutputs(); }
        catch (Exception ex) { Log.LogError(ex, "Player outputs did not stop"); }
        Mode = PlayerMode.None; // Play then starts the song again instead of resuming the previous source
        IsLoading = false;
        IsPlaying = false;
        Notice = Loc.T("player.error");
    }

    // ===== Listen or watch: the song alone, or the artist's clip =====

    private bool _wantClip;
    /// <summary>The clip is asked for (it stays so from song to song), instead of the song alone.</summary>
    public bool WantsClip => _wantClip;
    /// <summary>The clip is what plays now: often longer than the song, with scenes before or inside it.</summary>
    public bool IsClip => _mode == PlayerMode.Video && CurrentVideoId is { } id && _lookup?.Candidates.Any(c => c.Id == id && c.Kind == "clip") == true;

    /// <summary>What plays is a video that is not the song alone, and does not last as long as it.</summary>
    public bool HasOwnTiming => _current is { DurationMs: > 0 } t && _duration > 0 && Math.Abs(_duration - t.DurationMs / 1000.0) > Core.Lyrics.LyricsService.SameVersion
        && CurrentVideoId is { } id && _lookup?.Candidates.FirstOrDefault(c => c.Id == id) is { Kind: not "song" };

    public void ShowClip(bool on)
    {
        if (_wantClip == on) return;
        _wantClip = on;
        OnPropertyChanged(nameof(WantsClip));
        if (_current == null || IsRadio || IsPodcast || _mode == PlayerMode.None) return;
        // Same length: goes on from the same place. Else from the start.
        if (_lookup is { Clip: { Seconds: > 0 } c, Song: { Seconds: > 0 } s } && Math.Abs(c.Seconds - s.Seconds) <= 3) { _resumeAt = _position; _resumeTrackId = _current.Id; }
        StartTrack(_current);
    }

    private async Task<bool> PlayClipAsync(Track track, int generation, double startAt)
    {
        if (_host is not { IsAvailable: true }) return false;
        VideoLookup? lookup = null;
        try { lookup = await _videos.FindClipsAsync(track); } catch (YouTubeLookupException) { }
        if (generation != _generation) return true;
        if (lookup?.Clip is not { } clip) return false;
        _lookup = lookup;
        _tries = lookup.Candidates.Where(c => c.Kind == "clip").OrderByDescending(c => c.Id == clip.Id).Concat(lookup.PlayOrder.Where(c => c.Kind != "clip")).ToList();
        _tryIndex = 0;
        Mode = PlayerMode.Video;
        SourceLabel = "YouTube";
        Duration = clip.Seconds;
        _host.Load(clip.Id, startAt, VideoVolume);
        OnPropertyChanged(nameof(Candidates));
        OnPropertyChanged(nameof(CurrentVideoId));
        return true;
    }

    // ===== Playback =====

    private void StartTrack(Track? track) => Guard(StartTrackAsync(track), nameof(StartTrack));

    private async Task StartTrackAsync(Track? track)
    {
        int generation = ++_generation;
        StopOutputs();
        _lookup = null;
        OnPropertyChanged(nameof(Candidates));
        if (PodcastService.IsPodcast(track)) { StartEpisode(track!); return; }
        Current = track;
        Mode = PlayerMode.None;
        double startAt = track == null ? 0 : TakeStart(track);
        Duration = track is { DurationMs: > 0 } ? track.DurationMs / 1000.0 : 0;
        Position = startAt;
        Notice = "";
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(HasPrevious));
        if (track == null) { IsPlaying = false; IsLoading = false; Mode = PlayerMode.None; return; }
        SaveSession(); // a crash or a power cut still finds this song next time

        IsLoading = true;
        IsPlaying = true;
        // Liked state from the library (search results may already be there): the sound does not wait for it.
        Guard(RefreshLikeAsync(track, generation), nameof(RefreshLikeAsync), quiet: true);
        var settings = _settings.GetSettings().Player;

        // 0. The clip, when it is asked for.
        if (_wantClip)
        {
            if (await PlayClipAsync(track, generation, startAt)) return;
            _ = SayNoClipAsync(track, generation);
        }

        // 1. The user's own file: best quality and every audio option.
        if (settings.UseLocalFiles && FindLocal(track) is { } file && await PlayLocalAsync(track, file, generation, startAt)) return;
        if (generation != _generation) return;

        // 1b. Already downloaded (recent Shazam, or pre-downloaded as the next song): instant.
        if (_cache.Find(track) is { } cached && await PlayEngineAsync(track, FromCache(cached), generation, startAt))
        {
            _ = LoadCandidatesAsync(track, generation);
            return;
        }
        if (generation != _generation) return;

        // 2. Deezer, when chosen.
        if (settings.Source == "deezer" && _host is { IsAvailable: true })
        {
            var dz = await _deezer.FindDeezerTrackAsync(track);
            if (generation != _generation) return;
            if (dz is { } d)
            {
                Mode = PlayerMode.Deezer;
                SourceLabel = "Deezer";
                Duration = d.DurationSeconds;
                _deezerElapsed = 0;
                _deezerStartUtc = DateTime.UtcNow;
                _host.LoadDeezer(d.Id);
                _previewClock.Start();
                IsLoading = false;
                Notice = Loc.T("player.deezer_notice");
                return;
            }
        }

        // 3. The official YouTube player.
        if (_host is { IsAvailable: true })
        {
            try
            {
                var lookup = await _videos.FindAsync(track);
                if (generation != _generation) return;
                _lookup = lookup;
                OnPropertyChanged(nameof(Candidates));
                _tries = lookup.PlayOrder.ToList();
                _tryIndex = 0;
                if (_tries.Count > 0 && UseStreams && !_videoOnly.Contains(_tries[0].Id))
                {
                    // Audio only, in Shazim's engine (EQ, output device, real crossfade, no ads). Asking for its
                    // address takes a few seconds: meanwhile the video player starts, then hands over at the same place.
                    if (!_ytdlp.TryGetCached(_tries[0].Id, out _) && string.IsNullOrEmpty(settings.OutputDevice)) StartBridge(_tries[0].Id, startAt);
                    bool streamed = await PlayStreamAsync(track, _tries[0].Id, generation, startAt);
                    if (streamed || generation != _generation) return;
                    if (_bridge is BridgeState.On or BridgeState.Playing) { _bridge = BridgeState.Off; return; } // the video simply goes on
                    if (_bridge == BridgeState.Refused) { _bridge = BridgeState.Off; OnVideoFailed(_bridgeError); return; }
                }
                if (_tries.Count > 0)
                {
                    Mode = PlayerMode.Video;
                    SourceLabel = "YouTube";
                    _host.Load(_tries[0].Id, startAt, VideoVolume);
                    OnPropertyChanged(nameof(CurrentVideoId));
                    return;
                }
                if (UseStreams && await PlayStreamAsync(track, null, generation)) return;
                if (generation != _generation) return;
                if (await PlayFromAnySourceAsync(track, generation) || generation != _generation) return;
                FallBack(track, Loc.T("player.no_video"));
                return;
            }
            catch (YouTubeLookupException ex)
            {
                if (generation != _generation) return;
                // No video known: yt-dlp searches YouTube itself, then SoundCloud.
                if (UseStreams && await PlayStreamAsync(track, null, generation)) return;
                if (generation != _generation) return;
                if (await PlayFromAnySourceAsync(track, generation) || generation != _generation) return;
                FallBack(track, ex.Problem switch
                {
                    YouTubeProblem.NoKey => Loc.T("player.need_key"),
                    YouTubeProblem.BadKey => Loc.T("player.bad_key"),
                    YouTubeProblem.Quota => Loc.T("player.quota"),
                    YouTubeProblem.None => Loc.T("player.no_video"),
                    YouTubeProblem.Busy => Loc.T("player.busy"),
                    _ => Loc.T("player.offline")
                });
                return;
            }
        }
        // No WebView (the video player failed to start): full songs still come through yt-dlp.
        if (UseStreams && await PlayStreamAsync(track, null, generation)) return;
        if (generation != _generation) return;
        if (await PlayFromAnySourceAsync(track, generation) || generation != _generation) return;
        FallBack(track, Loc.T("player.no_webview"));
    }

    private async Task SayNoClipAsync(Track track, int generation)
    {
        await Task.Delay(1500); // the start of the sound clears the notices
        if (generation == _generation && _current?.Id == track.Id && Notice.Length == 0) Notice = Loc.T("player.no_clip");
    }

    /// <summary>No usable video: play the 30-second preview instead, and say why.</summary>
    private void FallBack(Track track, string reason)
    {
        if (track.HasPreview)
        {
            Mode = PlayerMode.Preview;
            SourceLabel = Loc.T("player.source_preview");
            Notice = Loc.F("player.preview_only", reason);
            _ownsPreview = true;
            _preview.Play(track);
            _previewClock.Start();
            IsPlaying = true;
        }
        else
        {
            Mode = PlayerMode.None;
            Notice = reason;
            IsPlaying = false;
            IsLoading = false;
        }
    }

    private void StopOutputs()
    {
        _bridge = BridgeState.Off;
        if (_mode == PlayerMode.Podcast) KeepPlace(now: true);
        _podcast.Stop();
        _host?.Stop();
        _host?.StopDeezer();
        _engine.Stop();
        _previewClock.Stop();
        SourceLabel = "";
        if (_ownsPreview) { _ownsPreview = false; _preview.Stop(); }
    }

    // ===== The user's own files =====

    private Core.Local.LocalFile? FindLocal(Track t) =>
        _settings.GetSettings().Player.UseLocalFiles ? _local.Find(t) : null;

    private double GainOf(Core.Local.LocalFile f) => _settings.GetSettings().Player.Normalize ? f.GainDb ?? 0 : 0;

    private async Task<bool> PlayLocalAsync(Track track, Core.Local.LocalFile file, int generation, double startAt)
    {
        if (!await PlayEngineAsync(track, new(file.Path, GainOf(file), file, null, null, file.DurationMs / 1000.0, file.Format), generation, startAt)) return false;
        MeasureLater(file);
        _ = PrefetchLocalGainAsync();
        return true;
    }

    /// <summary>Measures the loudness of files without a ReplayGain tag once (used from the next play on).</summary>
    private void MeasureLater(Core.Local.LocalFile file)
    {
        if (!_settings.GetSettings().Player.Normalize || file.GainDb != null) return;
        _ = Task.Run(async () =>
        {
            if (await LocalAudioEngine.MeasureGainAsync(file.Path) is { } g) _local.SetGain(file, g);
        });
    }

    private Task PrefetchLocalGainAsync()
    {
        if (PeekNext() is { } next && FindLocal(next) is { } f) MeasureLater(f);
        return Task.CompletedTask;
    }

    // ===== Audio streams (yt-dlp) =====

    private bool UseStreams => _settings.GetSettings().Player.UseYtDlp;
    /// <summary>A crossfade is opening the next song: no second one meanwhile.</summary>
    private bool _transitioning;
    /// <summary>Real length of what the engine plays (file tags or yt-dlp), 0 = ask the decoder.</summary>
    private double _knownDuration;
    private string? _streamVideoId;

    /// <summary>What the engine would play for <paramref name="t"/> right now: the user's file, or a stream already known.</summary>
    /// <summary>Something the engine can play now: a file of the user, a downloaded song, or a known stream.</summary>
    private sealed record EngineSource(string Source, double Gain, Core.Local.LocalFile? File, string? VideoId, VideoLookup? Lookup, double Duration, string Label);

    private static EngineSource FromCache(CachedAudio c) =>
        new(c.Path, 0, null, c.Source == "youtube" ? c.Id : null, null, c.Duration, c.Source == "soundcloud" ? "SoundCloud" : "YouTube");

    private EngineSource? EngineSourceFor(Track t)
    {
        if (FindLocal(t) is { } f) return new(f.Path, GainOf(f), f, null, null, f.DurationMs / 1000.0, f.Format);
        if (_cache.Find(t) is { } c) return FromCache(c);
        if (!UseStreams) return null;
        if (_prefetched is { } pre && pre.TrackId == t.Id && pre.Lookup.PlayOrder.FirstOrDefault() is { } v &&
            _ytdlp.TryGetCached(v.Id, out var s))
            return new(s.Url, 0, null, s.VideoId, pre.Lookup, s.Duration, "YouTube");
        if (_ytdlp.TryGetCachedSearch(t.Artist, t.Title, out var found))
            return new(found.Url, 0, null, found.VideoId, null, found.Duration, "YouTube");
        return null;
    }

    /// <summary>Plays a song from the cache (instant) or any engine source.</summary>
    private async Task<bool> PlayEngineAsync(Track track, EngineSource src, int generation, double startAt = 0)
    {
        try
        {
            if (!await _engine.StartAsync(src.Source, src.Gain, 0, () => generation == _generation, startAt, whole: src.VideoId != null && src.Source.StartsWith("https://", StringComparison.Ordinal) ? Keep(track, src.VideoId, src.Duration) : null)) return false;
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Engine source failed");
            return false;
        }
        _localFile = src.File;
        _streamVideoId = src.VideoId;
        _knownDuration = src.Duration;
        Mode = PlayerMode.Local;
        SourceLabel = src.Label;
        Duration = src.Duration > 0 ? src.Duration : track.DurationMs / 1000.0;
        IsLoading = false;
        IsPlaying = true;
        Notice = "";
        _previewClock.Start();
        OnPropertyChanged(nameof(CurrentVideoId));
        _ = PrefetchNextAsync();
        return true;
    }

    /// <summary>
    /// Half of the song played: the next one is downloaded now, so it starts at once
    /// (or crossfades without waiting).
    /// </summary>
    // ===== Internet radio =====

    private Core.Radio.RadioStation? _radio;
    private Core.Radio.RadioService _radios => App.Current.Services.GetRequiredService<Core.Radio.RadioService>();

    /// <summary>The station being played, or null.</summary>
    public Core.Radio.RadioStation? CurrentStation => IsRadio ? _radio : null;

    /// <summary>Plays a live station in the audio engine (EQ, output device). No queue: next/previous do nothing.</summary>
    public void PlayRadio(Core.Radio.RadioStation station) => Guard(PlayRadioAsync(station), nameof(PlayRadio));

    private async Task PlayRadioAsync(Core.Radio.RadioStation station)
    {
        int generation = ++_generation;
        StopOutputs();
        _radio = station;
        var t = station.ToTrack();
        t.IsFavorite = _radios.IsFavorite(station.Id);
        _queue.Set(new[] { t });
        Current = t;
        _lookup = null;
        _localFile = null;
        _streamVideoId = null;
        _knownDuration = 0;
        Position = Duration = 0;
        Notice = "";
        Mode = PlayerMode.Local;
        SourceLabel = "Radio";
        IsLoading = true;
        IsPlaying = true;
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(Upcoming));
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(CurrentStation));
        try
        {
            if (!await _engine.StartAsync(station.Url, 0, 0, () => generation == _generation)) return;
        }
        catch (Exception ex)
        {
            Log.LogInformation("Radio stream failed: {Message}", ex.Message);
            if (generation != _generation) return;
            IsLoading = false;
            IsPlaying = false;
            Notice = Loc.T("radio.unavailable");
            return;
        }
        IsLoading = false;
        _previewClock.Start();
        _ = _radios.ReportClickAsync(station);
    }

    // ===== Podcasts =====

    public const int PodcastBack = 15, PodcastForward = 30;
    private readonly PodcastPlayer _podcast = new();
    private readonly PodcastService _podcasts;
    private DateTime _placeKeptUtc;
    public bool IsPodcast => PodcastService.IsPodcast(_current);

    /// <summary>Plays an episode from where it was left (its file when downloaded). It replaces the queue, like a radio.</summary>
    public void PlayEpisode(PodcastShow show, PodcastEpisode episode)
    {
        var track = _podcasts.Remember(show, episode).ToTrack();
        if (_current?.Id == track.Id && _mode == PlayerMode.Podcast) { if (!_isPlaying) Resume(); return; }
        StartTrack(_queue.Set(new[] { track }));
        OnPropertyChanged(nameof(Upcoming));
    }

    private void StartEpisode(Track track)
    {
        Current = track;
        Mode = PlayerMode.None;
        Notice = "";
        if (_podcasts.Find(track.Id) is not { } state) { IsLoading = IsPlaying = false; Notice = Loc.T("podcast.unavailable"); return; }
        track.IsFavorite = _podcasts.IsFollowed(state.Show);
        Duration = track.DurationMs / 1000.0;
        Position = state.Position;
        IsLoading = IsPlaying = true;
        SourceLabel = Loc.T("podcast.badge");
        Mode = PlayerMode.Podcast;
        _placeKeptUtc = DateTime.UtcNow;
        _podcast.SetSpeed(_podcasts.Speed);
        // A little before the place it was left at: enough to get back into the sentence.
        _podcast.Start(_podcasts.FileOf(state) ?? state.Episode.AudioUrl, Math.Max(0, state.Position - 3));
        _previewClock.Start();
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(Speed));
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(HasPrevious));
    }

    /// <summary>Jumps by some seconds (podcasts).</summary>
    public void Skip(double seconds)
    {
        if (_duration > 0) SeekSeconds(Math.Clamp(_position + seconds, 0, Math.Max(0, _duration - 1)));
    }

    /// <summary>Saves the place in the episode: every 15 seconds, and at once on a pause or a change.</summary>
    private void KeepPlace(bool now = false)
    {
        if (_mode != PlayerMode.Podcast || _current == null || _isLoading || _position <= 0) return;
        if (!now && (!_isPlaying || (DateTime.UtcNow - _placeKeptUtc).TotalSeconds < 15)) return;
        _placeKeptUtc = DateTime.UtcNow;
        _podcasts.SavePosition(_current.Id, _position, _duration);
    }

    private void OnEpisodeEnded()
    {
        if (_mode != PlayerMode.Podcast || _current == null) return;
        _podcasts.SetDone(_current.Id, true);
        Mode = PlayerMode.None; // Play then starts it again; and its place must not be saved any more
        if (_queue.HasNext && !StopAfterCurrent) { Next(auto: true); return; }
        StopOutputs();
        IsPlaying = false;
        Position = 0;
        if (!StopAfterCurrent) return;
        StopAfterCurrent = false;
        StoppedAfterTrack?.Invoke(this, EventArgs.Empty);
    }

    private void OnEpisodeFailed()
    {
        if (_mode != PlayerMode.Podcast) return;
        RecoverFromError();
        Notice = Loc.T("podcast.unavailable");
    }

    private void OnShowsChanged(object? sender, EventArgs e) => Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        if (_current is not { } t || !IsPodcast || _podcasts.Find(t.Id) is not { } state) return;
        t.IsFavorite = _podcasts.IsFollowed(state.Show);
        OnPropertyChanged(nameof(IsFavorite));
    });

    private void CheckHalfway()
    {
        if (IsRadio) return;
        // After 3 seconds (not a quick skip): the next two songs are downloaded, so "next" starts at once.
        if (_current is not { } t || _halfwayDoneFor == t.Id || _position < 3) return;
        _halfwayDoneFor = t.Id;
        foreach (var next in _queue.Upcoming.Take(2))
        {
            if (FindLocal(next) != null || _cache.Find(next) != null) continue;
            string? videoId = _prefetched is { } pre && pre.TrackId == next.Id ? pre.Lookup.PlayOrder.FirstOrDefault()?.Id : null;
            _cache.Enqueue(next, videoId);
        }
    }

    private string? _halfwayDoneFor;

    /// <summary>Nothing on YouTube: downloads from a second source (SoundCloud) and plays it.</summary>
    private async Task<bool> PlayFromAnySourceAsync(Track track, int generation)
    {
        if (!UseStreams || !_settings.GetSettings().Player.SoundCloud) return false;
        Notice = Loc.T("player.searching_more");
        var c = await _cache.EnsureAsync(track);
        if (generation != _generation) return false;
        Notice = "";
        return c != null && await PlayEngineAsync(track, FromCache(c), generation);
    }

    /// <summary>
    /// Plays a YouTube audio stream in the engine: the known video, or (videoId null) what yt-dlp finds
    /// for "artist - title". False: not available (the video player or the preview is used).
    /// </summary>
    private async Task<bool> PlayStreamAsync(Track track, string? videoId, int generation, double startAt = 0)
    {
        if (!_ytdlp.IsInstalled) Notice = Loc.T("player.ytdlp_first");
        var stream = videoId != null ? await _ytdlp.GetAudioAsync(videoId) : await _ytdlp.SearchAudioAsync(track.Artist, track.Title);
        if (generation != _generation) return false;
        Notice = "";
        if (stream == null) return false;
        try
        {
            // Paused meanwhile: the video player keeps the song.
            if (_bridge == BridgeState.Playing && !_isPlaying) return false;
            bool Wanted() => generation == _generation && (_bridge != BridgeState.Playing || _isPlaying);
            if (!await _engine.StartAsync(stream.Url, 0, 0, Wanted, startAt, _bridge == BridgeState.Off ? null : FollowVideoAsync, Keep(track, stream.VideoId, stream.Duration))) return false;
        }
        catch (Exception ex)
        {
            Log.LogInformation("Audio stream refused or lost, using the video player: {Message}", ex.Message);
            _ytdlp.Forget(stream.VideoId);
            _videoOnly.Add(stream.VideoId);
            // Found by a search: the official player can still play that video.
            return videoId == null && generation == _generation && ContinueOnVideo(stream.VideoId, startAt);
        }
        if (_bridge != BridgeState.Off)
        {
            _bridge = BridgeState.Off;
            _host?.Stop();
        }
        _localFile = null;
        _streamVideoId = stream.VideoId;
        _knownDuration = stream.Duration;
        Mode = PlayerMode.Local;
        SourceLabel = "YouTube";
        Duration = stream.Duration > 0 ? stream.Duration : _engine.Duration;
        IsLoading = false;
        IsPlaying = true;
        _previewClock.Start();
        OnPropertyChanged(nameof(CurrentVideoId));
        _ = PrefetchNextAsync();
        return true;
    }

    // ===== Instant start: the video player first, then the engine =====

    /// <summary>Off, On (video asked), Playing (heard), Refused (YouTube does not allow this video outside its site).</summary>
    private enum BridgeState { Off, On, Playing, Refused }
    private BridgeState _bridge;
    private int _bridgeError;
    private DateTime _videoTickUtc;
    private double VideoNow => _position + (_isPlaying ? Math.Clamp((DateTime.UtcNow - _videoTickUtc).TotalSeconds, 0, 0.5) : 0);

    private void StartBridge(string videoId, double startAt)
    {
        if (_host is not { IsAvailable: true }) return;
        _bridge = BridgeState.On;
        Mode = PlayerMode.Video;
        SourceLabel = "YouTube";
        _host.Load(videoId, startAt, VideoVolume);
        OnPropertyChanged(nameof(CurrentVideoId));
    }

    /// <summary>
    /// The video plays while the stream comes in. The engine takes over once it has the complete song (YouTube refuses
    /// the end of some: those stay in the video player), exactly where the video is.
    /// </summary>
    private async Task<bool> FollowVideoAsync(Task<byte[]?> whole, Action<double> seek)
    {
        int generation = _generation;
        if (await whole == null)
        {
            if (generation == _generation && CurrentVideoId is { } id) _videoOnly.Add(id);
            return false;
        }
        for (int attempt = 0; attempt < 20 && generation == _generation && _bridge == BridgeState.Playing && _isPlaying; attempt++)
        {
            double at = VideoNow + 0.3;
            seek(at);
            var giveUp = DateTime.UtcNow.AddSeconds(1);
            while (VideoNow < at && DateTime.UtcNow < giveUp && generation == _generation && _isPlaying) await Task.Delay(10);
            if (Math.Abs(VideoNow - at) < 0.25) return true;
            await Task.Delay(500); // an ad, buffering, or the user just jumped: try again
        }
        // The video never started (blocked, very slow): the engine plays. Else the video keeps the song.
        return generation == _generation && _isPlaying && _bridge is BridgeState.On or BridgeState.Refused;
    }

    /// <summary>Videos whose sound YouTube only gives to its own player: played there directly, nothing more is asked.</summary>
    private readonly HashSet<string> _videoOnly = new();

    private bool ContinueOnVideo(string videoId, double at)
    {
        if (_host is not { IsAvailable: true }) return false;
        _tries = _tries.Where(t => t.Id != videoId).Prepend(new VideoCandidate { Id = videoId }).ToList();
        _tryIndex = 0;
        Mode = PlayerMode.Video;
        SourceLabel = "YouTube";
        IsLoading = true;
        IsPlaying = true;
        _host.Load(videoId, at, VideoVolume);
        OnPropertyChanged(nameof(CurrentVideoId));
        return true;
    }

    /// <summary>The stream stopped mid-song (refused, network): the video player goes on from there, not the next song.</summary>
    private void OnStreamInterrupted(double at)
    {
        if (_mode != PlayerMode.Local) return;
        if (IsRadio) { IsPlaying = false; Notice = Loc.T("radio.unavailable"); return; }
        if (_streamVideoId is { } id) { _ytdlp.Forget(id); _videoOnly.Add(id); if (ContinueOnVideo(id, at)) return; }
        Next(auto: true);
    }

    // ===== Songs the user is about to play =====

    /// <summary>A streamed song is kept once complete: next time it starts at once.</summary>
    private Action<byte[]> Keep(Track track, string videoId, double duration) => bytes => _cache.Add(track, videoId, bytes, duration);

    private Track? _warmNext;
    private bool _warming;

    /// <summary>
    /// The mouse is on this song: its video and stream address are looked up now, so a click starts it at once.
    /// One at a time, and only the last song pointed at waits.
    /// </summary>
    public async void Warm(Track track)
    {
        if (!UseStreams || Core.Radio.RadioService.IsRadio(track) || PodcastService.IsPodcast(track) || track.Id == _current?.Id) return;
        _warmNext = track;
        if (_warming) return;
        _warming = true;
        try
        {
            _ = _host?.EnsureReadyAsync();
            while (_warmNext is { } t)
            {
                _warmNext = null;
                if (FindLocal(t) != null || _cache.Find(t) != null) continue;
                try
                {
                    if ((await _videos.FindAsync(t)).PlayOrder.FirstOrDefault() is { } v && !_videoOnly.Contains(v.Id)) await _ytdlp.GetAudioAsync(v.Id);
                }
                catch (YouTubeLookupException) { await _ytdlp.SearchAudioAsync(t.Artist, t.Title); }
            }
        }
        catch (Exception ex) { Log.LogInformation("Song not prepared: {Message}", ex.Message); }
        finally { _warming = false; }
    }

    private void MaybeTransitionLocal()
    {
        var p = _settings.GetSettings().Player;
        if (StopAfterCurrent || !_isPlaying || _queue.Repeat == RepeatMode.One || _duration < 20) return;
        double remaining = _duration - _position;
        double lead = p.Crossfade ? CrossfadeLength(p) : p.Gapless ? 0.25 : -1;
        if (remaining <= lead + 25 && _prefetched?.TrackId != PeekNext()?.Id) _ = PrefetchNextAsync();
        if (lead <= 0 || remaining > lead || _transitioning) return;
        if (PeekNext() is { } next && EngineSourceFor(next) is { } src) TransitionEngine(next, src, Math.Max(0.2, remaining));
    }

    /// <summary>Real crossfade in the engine: both songs are mixed while one fades out and the other in.</summary>
    private void TransitionEngine(Track next, EngineSource src, double seconds) => Guard(TransitionEngineAsync(next, src, seconds), nameof(TransitionEngine));

    private async Task TransitionEngineAsync(Track next, EngineSource src, double seconds)
    {
        if (_queue.Next(auto: false) is not { } t || t.Id != next.Id) { StartTrack(_queue.Current); return; }
        int generation = ++_generation;
        _prefetched = null;
        _transitioning = true;
        try
        {
            if (!await _engine.StartAsync(src.Source, src.Gain, seconds, () => generation == _generation,
                whole: src.VideoId != null && src.Source.StartsWith("https://", StringComparison.Ordinal) ? Keep(next, src.VideoId, src.Duration) : null)) return;
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Crossfade failed");
            if (src.VideoId != null) _ytdlp.Forget(src.VideoId);
            if (generation == _generation) StartTrack(t);
            return;
        }
        finally { _transitioning = false; }
        _localFile = src.File;
        _streamVideoId = src.VideoId;
        if (src.Lookup != null) { _lookup = src.Lookup; _tries = src.Lookup.PlayOrder.ToList(); _tryIndex = 0; }
        Current = t;
        SourceLabel = src.Label;
        _knownDuration = src.Duration;
        Duration = src.Duration > 0 ? src.Duration : t.DurationMs / 1000.0;
        Position = 0;
        Notice = "";
        IsPlaying = true;
        OnPropertyChanged(nameof(Candidates));
        OnPropertyChanged(nameof(CurrentVideoId));
        OnPropertyChanged(nameof(Upcoming));
        OnPropertyChanged(nameof(HasNext));
        _ = RefreshLikeAsync(t, generation);
        if (src.File != null) MeasureLater(src.File);
    }

    private void OnVideoState(int state)
    {
        if (_mode != PlayerMode.Video) return;
        switch (state)
        {
            case 1:
                IsLoading = false;
                IsPlaying = true;
                if (Math.Abs(Speed - 1) > 0.01) _host?.SetRate(Speed);
                if (_bridge == BridgeState.On) { _bridge = BridgeState.Playing; _videoTickUtc = DateTime.UtcNow; }
                _ = PrefetchNextAsync();
                break;
            case 3: IsLoading = true; break;
            case 2: IsLoading = false; IsPlaying = false; break;
            case 0: Next(auto: true); break;
        }
    }

    private void OnVideoFailed(int code)
    {
        if (_current is not { } track) return;
        if (_bridge != BridgeState.Off) { _bridge = BridgeState.Refused; _bridgeError = code; IsLoading = true; return; } // the stream is on its way
        if (code == -1) { if (_mode == PlayerMode.Video || _isLoading) FallBack(track, Loc.T("player.no_webview")); return; }
        if (_mode != PlayerMode.Video) return;
        Log.LogInformation("Video refused by YouTube ({Code}), trying the next one", code);
        if (++_tryIndex < _tries.Count)
        {
            _host?.Load(_tries[_tryIndex].Id, 0, VideoVolume);
            OnPropertyChanged(nameof(CurrentVideoId));
            return;
        }
        _host?.Stop();
        FallBack(track, Loc.T("player.no_video"));
    }

    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewPlayer.Volume)) { ApplyVolume(); return; }
        if (e.PropertyName == nameof(PreviewPlayer.IsLoading) && _ownsPreview && !_preview.IsLoading) IsLoading = false;
        // Our preview could not play (expired address, no network): say so instead of a silent "playing".
        if (e.PropertyName == nameof(PreviewPlayer.ErrorTrackId) && _ownsPreview && _mode == PlayerMode.Preview &&
            _preview.ErrorTrackId != null && _preview.ErrorTrackId == _current?.Id) { RecoverFromError(); return; }
        if (e.PropertyName != nameof(PreviewPlayer.TrackId)) return;

        // A preview started elsewhere (library, track sheet): our player gives way.
        if (_preview.TrackId != null && (!_ownsPreview || _preview.TrackId != _current?.Id))
        {
            if (_ownsPreview) { _ownsPreview = false; _previewClock.Stop(); }
            if (_isPlaying) { if (_mode == PlayerMode.Video) _host?.Pause(); else if (_mode == PlayerMode.Podcast) _podcast.Pause(); IsPlaying = false; }
        }
    }

    private void RefreshFavorite() => Guard(RefreshFavoriteAsync(), nameof(RefreshFavorite), quiet: true);

    private async Task RefreshFavoriteAsync()
    {
        if (_current is not { } t || IsRadio || IsPodcast) return; // their heart does not come from the library
        var saved = await _library.FindSameAsync(t);
        if (_current?.Id != t.Id) return;
        t.IsFavorite = saved?.IsFavorite == true;
        OnPropertyChanged(nameof(IsFavorite));
    }
}
