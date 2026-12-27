using Android.App;
using Android.Content;
using Android.Media;
using Android.Net.Wifi;
using Android.OS;
using Shazim.Core.Logging;
using Shazim.Core.Services;

namespace Kelzik;

/// <summary>Android's own player: streams and files, any speed, screen off. Main thread, so are its events.</summary>
public sealed class Engine : BroadcastReceiver, IAudioEngine, AudioManager.IOnAudioFocusChangeListener
{
    private static readonly ILogger<Engine> Log = new FileLogger<Engine>();
    private readonly Context _context;
    private readonly AudioManager _audio;
    private readonly AudioFocusRequestClass _focus;
    private readonly WifiManager.WifiLock? _wifi;
    private readonly PowerManager.WakeLock? _awake;
    private MediaPlayer? _player;
    private bool _ready, _wanted, _resumeLater;
    private double _startAt, _speed = 1, _volume = 1;
    private int _run;

    public event Action? Ended;
    public event Action? Failed;
    public event Action<bool>? Waiting;
    public event Action<bool>? Interrupted;

    public Engine(Context context)
    {
        _context = context;
        _audio = (AudioManager)context.GetSystemService(Context.AudioService)!;
        _focus = new AudioFocusRequestClass.Builder(AudioFocus.Gain).SetAudioAttributes(Attributes)!.SetOnAudioFocusChangeListener(this)!.Build()!;
        _wifi = ((WifiManager?)context.GetSystemService(Context.WifiService))?.CreateWifiLock(Android.Net.WifiMode.FullHighPerf, "Kelzik");
        _wifi?.SetReferenceCounted(false);
        _awake = ((PowerManager?)context.GetSystemService(Context.PowerService))?.NewWakeLock(WakeLockFlags.Partial, "Kelzik:next");
        _awake?.SetReferenceCounted(false);
        context.RegisterReceiver(this, new IntentFilter(AudioManager.ActionAudioBecomingNoisy));
    }

    private static AudioAttributes Attributes => new AudioAttributes.Builder().SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build()!;

    public double Position => _ready && _player != null ? _player.CurrentPosition / 1000.0 : _startAt;
    public double Duration => _ready && _player is { Duration: > 0 } p ? p.Duration / 1000.0 : 0;

    public void Play(string source, double startAt, double speed)
    {
        // Not Stop(): between two songs the sound stays ours, and the phone must not fall asleep before the next one is ready.
        _resumeLater = false;
        Release();
        _awake?.Acquire(60_000);
        _wifi?.Acquire();
        (_startAt, _speed, _wanted) = (startAt, speed, true);
        Open(source, ++_run, retry: source.StartsWith("http", StringComparison.OrdinalIgnoreCase));
    }

    private void Open(string source, int run, bool retry)
    {
        var player = _player = new MediaPlayer();
        player.SetWakeMode(_context, WakeLockFlags.Partial);
        player.SetAudioAttributes(Attributes);
        player.Prepared += (_, _) =>
        {
            if (run != _run) return;
            _ready = true;
            player.SetVolume((float)_volume, (float)_volume);
            if (_startAt > 1) player.SeekTo((long)(_startAt * 1000), MediaPlayerSeekMode.ClosestSync);
            if (_wanted) Run();
            Waiting?.Invoke(false);
            Asleep();
        };
        player.Completion += (_, _) => { if (run == _run && _ready) Ended?.Invoke(); };
        player.Info += (_, e) =>
        {
            if (run != _run) return;
            if (e.What == MediaInfo.BufferingStart) Waiting?.Invoke(true);
            else if (e.What == MediaInfo.BufferingEnd) Waiting?.Invoke(false);
        };
        player.Error += (_, e) =>
        {
            e.Handled = true; // else Completion follows, and the episode would count as heard
            if (run != _run) return;
            Log.LogInformation("Not played: {What} {Extra}", e.What.ToString(), e.Extra.ToString());
            Fail(source, run, retry && !_ready);
        };
        try
        {
            if (source.StartsWith("content:", StringComparison.Ordinal)) player.SetDataSource(_context, Android.Net.Uri.Parse(source)!);
            else player.SetDataSource(source);
            player.PrepareAsync();
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.LogInformation("Not opened: {Message}", ex.Message ?? "");
            new Handler(Looper.MainLooper!).Post(() => { if (run == _run) Fail(source, run, retry); });
        }
    }

    /// <summary>Android's player gives up on some chains of redirections: once, it is handed the last address.</summary>
    private async void Fail(string source, int run, bool retry)
    {
        Release();
        if (retry)
        {
            var last = await Task.Run(() => LastAddressAsync(source));
            if (run != _run) return;
            if (last != null && last != source) { Open(last, run, retry: false); return; }
        }
        _wanted = false;
        Quiet();
        Failed?.Invoke();
    }

    private static async Task<string?> LastAddressAsync(string source)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            using var r = await http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead);
            return r.RequestMessage?.RequestUri?.AbsoluteUri;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.OperationCanceledException) { return null; }
    }

    private void Run()
    {
        if (_audio.RequestAudioFocus(_focus) != AudioFocusRequest.Granted) { _wanted = false; Interrupted?.Invoke(false); return; } // a call
        _wifi?.Acquire();
        _player!.Start();
        ApplySpeed();
    }

    /// <summary>Setting a speed starts the player: only while it plays.</summary>
    private void ApplySpeed()
    {
        if (!_ready || !_wanted || _player == null) return;
        try { if (_speed != 1 || _player.PlaybackParams.Speed != 1) _player.PlaybackParams = new PlaybackParams().SetSpeed((float)_speed)!.SetPitch(1)!; }
        catch (Java.Lang.Exception ex) { Log.LogInformation("Speed refused: {Message}", ex.Message ?? ""); } // a live stream
    }

    public void Pause() { _resumeLater = false; Hold(); }

    private void Hold()
    {
        _wanted = false;
        if (_ready && _player is { IsPlaying: true }) _player.Pause();
        if (_wifi is { IsHeld: true }) _wifi.Release();
    }

    public void Resume() { _wanted = true; if (_ready) Run(); }

    public void Seek(double seconds)
    {
        if (_ready) _player!.SeekTo((long)(seconds * 1000), MediaPlayerSeekMode.ClosestSync);
        else _startAt = seconds;
    }

    public void SetSpeed(double speed) { _speed = speed; ApplySpeed(); }

    public void SetVolume(double volume)
    {
        _volume = Math.Clamp(volume, 0, 1);
        if (_ready) _player!.SetVolume((float)_volume, (float)_volume);
    }

    public void Stop()
    {
        _run++;
        _wanted = _resumeLater = false;
        Release();
        Quiet();
    }

    private void Release()
    {
        _ready = false;
        _player?.Release();
        _player = null;
    }

    private void Quiet()
    {
        _startAt = 0;
        _audio.AbandonAudioFocusRequest(_focus);
        if (_wifi is { IsHeld: true }) _wifi.Release();
        Asleep();
    }

    /// <summary>The player keeps the phone awake by itself once it plays.</summary>
    private void Asleep() { if (_awake is { IsHeld: true }) _awake.Release(); }

    /// <summary>A call or another app: pauses, and goes on after a short one.</summary>
    public void OnAudioFocusChange(AudioFocus change)
    {
        if (change is AudioFocus.Loss or AudioFocus.LossTransient)
        {
            if (!_wanted) return;
            Hold();
            _resumeLater = change == AudioFocus.LossTransient;
            Interrupted?.Invoke(false);
        }
        else if (change == AudioFocus.Gain && _resumeLater)
        {
            _resumeLater = false;
            Resume();
            Interrupted?.Invoke(true);
        }
    }

    /// <summary>Headphones unplugged: not a word out loud.</summary>
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (!_wanted) return;
        Pause();
        Interrupted?.Invoke(false);
    }
}
