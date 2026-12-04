using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Shazim.App.Infrastructure;
using Shazim.App.Views;
using Shazim.Core.Models;
using Shazim.Core.Player;
using Shazim.Core.Services;
using Shazim.Core.Video;

namespace Shazim.App.Services;

public enum PlayerMode { None, Video, Preview }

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

    public PlayerService(PreviewPlayer preview, YouTubeVideoService videos, LibraryService library, SettingsService settings)
    {
        _preview = preview;
        _videos = videos;
        _library = library;
        _settings = settings;
        var p = settings.GetSettings().Player;
        _queue.Shuffle = p.Shuffle;
        _queue.Repeat = p.Repeat switch { "all" => RepeatMode.All, "one" => RepeatMode.One, _ => RepeatMode.Off };

        _preview.Finished += (_, _) => { if (_ownsPreview && _mode == PlayerMode.Preview) Next(auto: true); };
        _preview.PropertyChanged += OnPreviewChanged;
        _previewClock.Tick += (_, _) =>
        {
            if (_mode != PlayerMode.Preview || !_ownsPreview) return;
            Duration = _preview.DurationSeconds;
            Position = _preview.PositionSeconds;
        };
        _library.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(RefreshFavorite);
    }

    // ===== State =====

    public Track? Current { get => _current; private set { if (Set(ref _current, value)) { OnPropertyChanged(nameof(HasTrack)); OnPropertyChanged(nameof(IsFavorite)); } } }
    public bool HasTrack => _current != null;
    public PlayerMode Mode { get => _mode; private set { if (Set(ref _mode, value)) OnPropertyChanged(nameof(IsVideo)); } }
    public bool IsVideo => _mode == PlayerMode.Video;
    public bool IsPlaying { get => _isPlaying; private set => Set(ref _isPlaying, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public double Position { get => _position; private set => Set(ref _position, value); }
    public double Duration { get => _duration; private set => Set(ref _duration, value); }
    public bool IsFavorite => _current?.IsFavorite == true;

    /// <summary>Why the track plays as a preview, or why it cannot play (shown under the title).</summary>
    public string Notice { get => _notice; private set => Set(ref _notice, value); }

    /// <summary>Videos found for the current track (for "not the right video?").</summary>
    public IReadOnlyList<VideoCandidate> Candidates => _lookup?.Candidates ?? (IReadOnlyList<VideoCandidate>)Array.Empty<VideoCandidate>();
    public string? CurrentVideoId => _mode == PlayerMode.Video && _tryIndex < _tries.Count ? _tries[_tryIndex].Id : null;

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value && _current != null); }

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
    public bool IsAudible => _isPlaying || _isLoading;

    // ===== Video surface =====

    public void Attach(YouTubeHost host)
    {
        _host = host;
        host.StateChanged += OnVideoState;
        host.TimeChanged += (p, d) =>
        {
            if (_mode != PlayerMode.Video) return;
            if (d > 0) Duration = d;
            Position = p;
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
        if (_mode == PlayerMode.Video) _host?.Pause();
        else if (_mode == PlayerMode.Preview && _ownsPreview) _preview.Pause();
        IsPlaying = false;
    }

    public void Resume()
    {
        if (_current == null) return;
        if (_mode == PlayerMode.Video) { _host?.Play(); IsPlaying = true; }
        else if (_mode == PlayerMode.Preview && _ownsPreview && _preview.TrackId == _current.Id) { _preview.Resume(); IsPlaying = true; }
        else StartTrack(_current);
    }

    public void Next(bool auto = false)
    {
        var next = _queue.Next(auto);
        if (next == null) { if (auto) { StopOutputs(); IsPlaying = false; Position = 0; } return; }
        StartTrack(next);
        OnPropertyChanged(nameof(Upcoming));
    }

    public void Previous()
    {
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
        if (_mode == PlayerMode.Video) _host?.Seek(seconds);
        else if (_mode == PlayerMode.Preview && _preview.DurationSeconds > 0) _preview.Seek(seconds / _preview.DurationSeconds);
        Position = seconds;
    }

    /// <summary>Volume shared with previews (0..1, perceptual curve).</summary>
    public void ApplyVolume() => _host?.SetVolume(VideoVolume);
    private int VideoVolume => (int)Math.Round(_preview.Volume * _preview.Volume * 100);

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
        var saved = await _library.LikeAsync(t, !t.IsFavorite);
        if (_current?.Id == t.Id)
        {
            t.IsFavorite = saved.IsFavorite;
            OnPropertyChanged(nameof(IsFavorite));
        }
    }

    /// <summary>"Not the right video?": plays another candidate and remembers the choice.</summary>
    public void ChooseVideo(VideoCandidate video)
    {
        if (_current == null || _lookup == null) return;
        _videos.Choose(_current, video.Id);
        _tries = _lookup.PlayOrder.ToList();
        _tryIndex = 0;
        Mode = PlayerMode.Video;
        Notice = "";
        _host?.Load(video.Id, 0, VideoVolume);
        OnPropertyChanged(nameof(CurrentVideoId));
    }

    // ===== Playback =====

    private async void StartTrack(Track? track)
    {
        int generation = ++_generation;
        StopOutputs();
        _lookup = null;
        OnPropertyChanged(nameof(Candidates));
        Current = track;
        Position = Duration = 0;
        Notice = "";
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(HasPrevious));
        if (track == null) { IsPlaying = false; IsLoading = false; Mode = PlayerMode.None; return; }

        // Liked state from the library (search results may already be there).
        if (await _library.FindSameAsync(track) is { } saved && generation == _generation) track.IsFavorite = saved.IsFavorite;
        OnPropertyChanged(nameof(IsFavorite));

        IsLoading = true;
        IsPlaying = true;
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
                if (_tries.Count > 0)
                {
                    Mode = PlayerMode.Video;
                    _host.Load(_tries[0].Id, 0, VideoVolume);
                    OnPropertyChanged(nameof(CurrentVideoId));
                    return;
                }
                FallBack(track, Loc.T("player.no_video"));
                return;
            }
            catch (YouTubeLookupException ex)
            {
                if (generation != _generation) return;
                FallBack(track, ex.Problem switch
                {
                    YouTubeProblem.NoKey => Loc.T("player.need_key"),
                    YouTubeProblem.BadKey => Loc.T("player.bad_key"),
                    YouTubeProblem.Quota => Loc.T("player.quota"),
                    _ => Loc.T("player.offline")
                });
                return;
            }
        }
        FallBack(track, Loc.T("player.no_webview"));
    }

    /// <summary>No usable video: play the 30-second preview instead, and say why.</summary>
    private void FallBack(Track track, string reason)
    {
        if (track.HasPreview)
        {
            Mode = PlayerMode.Preview;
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
        _host?.Stop();
        _previewClock.Stop();
        if (_ownsPreview) { _ownsPreview = false; _preview.Stop(); }
    }

    private void OnVideoState(int state)
    {
        if (_mode != PlayerMode.Video) return;
        switch (state)
        {
            case 1: IsLoading = false; IsPlaying = true; break;
            case 3: IsLoading = true; break;
            case 2: IsLoading = false; IsPlaying = false; break;
            case 0: Next(auto: true); break;
        }
    }

    private void OnVideoFailed(int code)
    {
        if (_current is not { } track) return;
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
        if (e.PropertyName != nameof(PreviewPlayer.TrackId)) return;

        // A preview started elsewhere (library, track sheet): our player gives way.
        if (_preview.TrackId != null && (!_ownsPreview || _preview.TrackId != _current?.Id))
        {
            if (_ownsPreview) { _ownsPreview = false; _previewClock.Stop(); }
            if (_isPlaying) { if (_mode == PlayerMode.Video) _host?.Pause(); IsPlaying = false; }
        }
    }

    private async void RefreshFavorite()
    {
        if (_current is not { } t) return;
        var saved = await _library.FindSameAsync(t);
        if (_current?.Id != t.Id) return;
        t.IsFavorite = saved?.IsFavorite == true;
        OnPropertyChanged(nameof(IsFavorite));
    }
}
