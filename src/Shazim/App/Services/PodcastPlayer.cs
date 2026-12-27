using System.Windows.Threading;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Shazim.App.Services;

/// <summary>
/// Plays an episode with Windows' own media player: it reads hours of audio without keeping them in memory, and
/// changes the speed without changing the voices, which Shazim's engine does not do. UI thread; so are its events.
/// </summary>
internal sealed class PodcastPlayer : IDisposable
{
    private static readonly Core.Logging.ILogger<PodcastPlayer> Log = new Core.Services.FileLogger<PodcastPlayer>();
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private MediaPlayer? _player;
    private double _volume = 1, _speed = 1, _startAt;
    private string? _device;
    private int _run;

    /// <summary>Waiting for data (true), or playing or paused (false).</summary>
    public event Action<bool>? Loading;
    public event Action? Ended;
    public event Action? Failed;

    public double Position => _player == null ? 0 : _startAt > 0 ? _startAt : _player.PlaybackSession.Position.TotalSeconds;
    public double Duration => _player?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0;

    /// <summary>Plays a web address or a file, from <paramref name="startAt"/> seconds.</summary>
    public void Start(string source, double startAt)
    {
        Stop();
        int run = ++_run;
        _startAt = startAt;
        var player = _player = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Media, Volume = _volume };
        player.CommandManager.IsEnabled = false; // Shazim's own media controls already answer the keys
        player.MediaOpened += (_, _) => On(run, () =>
        {
            player.PlaybackSession.PlaybackRate = _speed;
            if (_startAt > 0) player.PlaybackSession.Position = TimeSpan.FromSeconds(_startAt);
            _startAt = 0;
            Loading?.Invoke(false);
        });
        player.MediaEnded += (_, _) => On(run, () => Ended?.Invoke());
        player.MediaFailed += (_, e) =>
        {
            var why = $"{e.Error} {e.ExtendedErrorCode?.HResult:X8}";
            On(run, () => { Log.LogInformation("Episode not played: {Message}", why); Failed?.Invoke(); });
        };
        player.PlaybackSession.PlaybackStateChanged += (s, _) =>
        {
            var state = s.PlaybackState;
            On(run, () =>
            {
                if (_startAt > 0) return; // not open yet
                if (state is MediaPlaybackState.Buffering) Loading?.Invoke(true);
                else if (state is MediaPlaybackState.Playing or MediaPlaybackState.Paused) Loading?.Invoke(false);
            });
        };
        ApplyDevice(run);
        player.Source = MediaSource.CreateFromUri(new Uri(source));
        player.Play();
    }

    /// <summary>Runs on the UI thread, unless another episode started meanwhile.</summary>
    private void On(int run, Action action) => _dispatcher.BeginInvoke(() => { if (run == _run && _player != null) action(); });

    public void Pause() => _player?.Pause();
    public void Resume() => _player?.Play();

    public void Seek(double seconds)
    {
        if (_player == null) return;
        if (_startAt > 0) _startAt = Math.Max(0.01, seconds); // not open yet: it will start there
        else _player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, seconds));
    }

    public void SetVolume(double gain) { _volume = Math.Clamp(gain, 0, 1); if (_player != null) _player.Volume = _volume; }
    public void SetSpeed(double speed) { _speed = speed; if (_player != null) _player.PlaybackSession.PlaybackRate = speed; }

    /// <summary>The output chosen in the settings (null: the one of Windows).</summary>
    public void SetDevice(string? id)
    {
        if (id == _device) return;
        _device = id;
        ApplyDevice(_run);
    }

    private async void ApplyDevice(int run)
    {
        try
        {
            // Windows' newer interfaces name the same device with this longer path.
            var device = _device == null ? null : await Windows.Devices.Enumeration.DeviceInformation.CreateFromIdAsync(
                $@"\\?\SWD#MMDEVAPI#{_device}#{{e6327cad-dcec-4949-ae8a-991e976a79d2}}");
            if (run == _run && _player != null) _player.AudioDevice = device;
        }
        catch (Exception ex) { Log.LogInformation("Output device not used for the podcast: {Message}", ex.Message); } // unplugged
    }

    public void Stop()
    {
        _run++;
        if (_player == null) return;
        var player = _player;
        _player = null;
        _startAt = 0;
        player.Pause();
        (player.Source as IDisposable)?.Dispose();
        player.Dispose();
    }

    public void Dispose() => Stop();
}
