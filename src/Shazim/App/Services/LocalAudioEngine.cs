using System.Windows;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Shazim.App.Services;

/// <summary>Listening modes (equaliser presets) for the user's own files.</summary>
public static class EqPreset
{
    public const string Flat = "flat";
    public const string Bass = "bass";
    public const string Vocal = "vocal";
    public const string Treble = "treble";
    /// <summary>Soft: tames the highs for long listening.</summary>
    public const string Soft = "soft";
    /// <summary>Warm, narrow "radio" sound.</summary>
    public const string Radio = "radio";
    /// <summary>Night: less bass and treble, voices forward, for low volume.</summary>
    public const string Night = "night";
    /// <summary>The user's own ten sliders (<see cref="Core.Audio.GraphicEq"/>).</summary>
    public const string Custom = "custom";
    public static readonly string[] All = { Flat, Bass, Vocal, Treble, Soft, Radio, Night, Custom };

    /// <summary>(kind, frequency, Q, gain dB). Kind: L low shelf, H high shelf, P peak, LP low pass, HP high pass.</summary>
    public static (char Kind, float Freq, float Q, float Db)[] Bands(string preset) => preset switch
    {
        Bass => new[] { ('L', 110f, 0.7f, 6f), ('P', 60f, 1f, 2f) },
        Vocal => new[] { ('L', 150f, 0.7f, -3f), ('P', 2500f, 0.9f, 4f), ('P', 5000f, 1.2f, 1.5f) },
        Treble => new[] { ('H', 6000f, 0.7f, 5f) },
        Soft => new[] { ('H', 5000f, 0.7f, -6f), ('P', 3000f, 1.2f, -2f) },
        Radio => new[] { ('H', 80f, 0.7f, 0f), ('P', 1200f, 0.8f, 4f), ('L', 180f, 0.7f, -8f), ('H', 5500f, 0.7f, -10f) },
        Night => new[] { ('L', 120f, 0.7f, -5f), ('P', 2000f, 0.8f, 3f), ('H', 7000f, 0.7f, -4f) },
        _ => Array.Empty<(char, float, float, float)>(),
    };
}

/// <summary>
/// Plays the user's own audio files with NAudio: chosen output device, loudness normalisation,
/// listening modes (equaliser), and a real crossfade (both songs mixed sample by sample).
/// Commands come from the UI thread; audio runs on WASAPI's thread.
/// </summary>
public sealed class LocalAudioEngine : IDisposable
{
    private static readonly Core.Logging.ILogger<LocalAudioEngine> Log = new Core.Services.FileLogger<LocalAudioEngine>();
    private static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    private readonly MixingSampleProvider _mixer = new(Format) { ReadFully = true };
    private readonly Equalizer _eq;
    private readonly MasterStage _master;
    private WasapiOut? _output;
    private string? _deviceId;
    /// <summary>The device the output really plays on.</summary>
    private string? _boundId;
    /// <summary>The user wants sound (playing, not paused/stopped): the output is reopened for it after a device change.</summary>
    private bool _wantPlaying;
    private readonly MMDeviceEnumerator _devices = Task.Run(() => new MMDeviceEnumerator()).GetAwaiter().GetResult();
    private readonly DeviceWatcher _watcher;
    private Voice? _current;
    private Voice? _leaving;

    /// <summary>Raised on the UI thread when the current file has played to its end.</summary>
    public event Action? Ended;
    /// <summary>Raised on the UI thread when the source failed mid-song, with the place reached (seconds).</summary>
    public event Action<double>? Interrupted;

    public LocalAudioEngine()
    {
        _eq = new Equalizer(_mixer);
        _master = new MasterStage(_eq);
        _watcher = new DeviceWatcher(OnDevicesChanged);
        try { _devices.RegisterEndpointNotificationCallback(_watcher); } catch (Exception ex) { Log.LogError(ex, "Audio device notifications unavailable"); }
    }

    public bool IsActive => _current != null;
    public bool IsPaused => _output?.PlaybackState == PlaybackState.Paused;
    public double Position => _current?.Position ?? 0;
    public double Duration => _current?.Duration ?? 0;

    public void SetVolume(double gain) => _master.Gain = (float)Math.Clamp(gain, 0, 1);
    public void SetEq(string preset, IReadOnlyList<double>? custom = null) => _eq.Apply(preset, custom);

    /// <summary>Output device id (Windows), or null for the default one. Applied to the next song.</summary>
    public void SetDevice(string? id)
    {
        if (id == _deviceId) return;
        _deviceId = id;
        if (_output != null) Rebuild();
    }

    /// <summary>
    /// Opens the output again on the right device, keeping what plays (the mix is the source).
    /// Needed when Windows' default device changes (a headset plugged in, chosen in the sound menu) or the
    /// device in use disappears: a WASAPI output stays bound to its device and would play into the void.
    /// </summary>
    private void Rebuild()
    {
        // The wish, not the old output's state: after a device error NAudio has already marked it Stopped.
        bool wasPlaying = _wantPlaying && _current != null;
        var old = _output;
        _output = null;
        _boundId = null;
        // Stopped before the new one starts: two outputs must never read the mix at once.
        if (old != null) Task.Run(() => { try { old.Stop(); old.Dispose(); } catch { } }).Wait(2000);
        if (_current == null) return; // opened again at the next song
        EnsureOutput();
        if (wasPlaying) { try { _output?.Play(); } catch (Exception ex) { Log.LogError(ex, "Audio output did not restart"); } }
    }

    /// <summary>Windows tells a device change (any thread): the output follows the default device.</summary>
    private void OnDevicesChanged()
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_output == null)
            {
                // No device at all a moment ago: one is back, so play on it.
                if (_wantPlaying && _current != null) Rebuild();
                return;
            }
            if (!string.IsNullOrEmpty(_deviceId) && _boundId == _deviceId && DeviceAlive(_deviceId)) return;
            if (string.IsNullOrEmpty(_deviceId) && _boundId != null && _boundId == DefaultId()) return;
            Log.LogInformation("Audio device changed: output opened again");
            Rebuild();
        });
    }

    private static string? DefaultId()
    {
        try { return Task.Run(() => new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID).GetAwaiter().GetResult(); }
        catch { return null; }
    }

    private static bool DeviceAlive(string id)
    {
        try { return Task.Run(() => new MMDeviceEnumerator().GetDevice(id).State == DeviceState.Active).GetAwaiter().GetResult(); }
        catch { return false; }
    }

    /// <summary>Receives Windows' audio device notifications (kept alive with the enumerator).</summary>
    private sealed class DeviceWatcher : NAudio.CoreAudioApi.Interfaces.IMMNotificationClient
    {
        private readonly Action _changed;
        public DeviceWatcher(Action changed) => _changed = changed;
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) { if (flow == DataFlow.Render && role == Role.Multimedia) _changed(); }
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _changed();
        public void OnDeviceRemoved(string deviceId) => _changed();
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }

    /// <summary>
    /// Plays a file or a web stream address from <paramref name="startAt"/> seconds, once its first sound is there
    /// (whatever plays stops then, or fades out over <paramref name="crossfadeSeconds"/>). Returns false when
    /// <paramref name="stillWanted"/> says the user moved on meanwhile (nothing changes then).
    /// <paramref name="takeOver"/> holds the start back once the song is ready (to follow the video player): it receives the
    /// complete file to come and a way to jump, and answers whether to start.
    /// <paramref name="whole"/>: for a song on the web, receives the complete file once fetched (any thread).
    /// </summary>
    public async Task<bool> StartAsync(string source, double gainDb, double crossfadeSeconds, Func<bool> stillWanted, double startAt = 0, Func<Task<byte[]?>, Action<double>, Task<bool>>? takeOver = null, Action<byte[]>? whole = null)
    {
        var v = Open(source, gainDb, startAt, whole != null);
        if (whole != null) _ = v.Whole.ContinueWith(t => { if (t.Result is { } bytes) whole(bytes); }, TaskScheduler.Default);
        try { await v.Ready.WaitAsync(TimeSpan.FromSeconds(20)); }
        catch { v.Dispose(); throw; }
        if (takeOver != null && !await takeOver(v.Whole, v.Seek)) { v.Dispose(); return false; }
        if (!stillWanted()) { v.Dispose(); return false; }
        bool crossfade = crossfadeSeconds > 0 && _current != null;
        v.FadeIn(crossfade ? crossfadeSeconds : 0.05);
        if (crossfade)
        {
            if (_leaving != null) { _mixer.RemoveMixerInput(_leaving); _leaving.Dispose(); }
            _leaving = _current;
            _leaving!.FadeOut(crossfadeSeconds);
        }
        else RemoveAll();
        _current = v;
        _mixer.AddMixerInput(v);
        StartOutput();
        return true;
    }

    /// <summary>Plays the mix; throws when Windows gives no output, so the player falls back instead of showing a silent "playing".</summary>
    private void StartOutput()
    {
        EnsureOutput();
        if (_output == null) { RemoveAll(); throw new InvalidOperationException("No audio output device"); }
        _wantPlaying = true;
        _output.Play();
    }

    public void Pause() { _wantPlaying = false; try { _output?.Pause(); } catch (Exception ex) { Log.LogError(ex, "Pause failed"); } }
    public void Resume() { _wantPlaying = true; try { EnsureOutput(); _output?.Play(); } catch (Exception ex) { Log.LogError(ex, "Resume failed"); } }
    public void Seek(double seconds) => _current?.Seek(seconds);

    public void Stop()
    {
        RemoveAll();
        _wantPlaying = false;
        try { _output?.Pause(); } catch { }
    }

    private void RemoveAll()
    {
        _mixer.RemoveAllMixerInputs();
        _current?.Dispose();
        _leaving?.Dispose();
        _current = _leaving = null;
    }

    private Voice Open(string source, double gainDb, double startAt, bool song)
    {
        var v = new Voice(source, (float)Math.Pow(10, Math.Clamp(gainDb, -15, 9) / 20), startAt, song);
        v.Finished += voice =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (voice == _leaving) { _leaving = null; voice.Dispose(); return; }
                if (voice != _current) { voice.Dispose(); return; }
                _current = null;
                bool failed = voice.Failed;
                double at = voice.Position;
                voice.Dispose();
                if (failed) Interrupted?.Invoke(at); else Ended?.Invoke();
            });
        };
        return v;
    }

    private void EnsureOutput()
    {
        if (_output != null) return;
        try
        {
            string? id = _deviceId;
            // WASAPI objects are created on the thread pool (MTA), like the preview player's.
            var (mine, boundId) = Task.Run(() =>
            {
                MMDevice? device = null;
                if (!string.IsNullOrEmpty(id))
                {
                    try { device = new MMDeviceEnumerator().GetDevice(id); if (device.State != DeviceState.Active) device = null; } catch { device = null; }
                }
                device ??= new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var output = new WasapiOut(device, AudioClientShareMode.Shared, true, 150);
                output.Init(new SampleToWaveProvider(_master));
                return (output, device.ID);
            }).GetAwaiter().GetResult();
            _output = mine;
            _boundId = boundId;
            mine.PlaybackStopped += (_, e) =>
            {
                if (e.Exception == null) return;
                // The device went away mid-song: open the output again (default device) instead of staying silent.
                Log.LogError(e.Exception, "Audio output stopped");
                Application.Current?.Dispatcher.BeginInvoke(() => { if (_output == mine) Rebuild(); });
            };
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Audio output unavailable");
        }
    }

    /// <summary>Loudness correction for a file: brings its average level to about -16 dBFS RMS (~ -14 LUFS), between -12 and +6 dB.</summary>
    public static Task<double?> MeasureGainAsync(string path, CancellationToken ct = default) => Task.Run<double?>(() =>
    {
        try
        {
            using var reader = new MediaFoundationReader(path);
            var s = reader.ToSampleProvider();
            var buffer = new float[s.WaveFormat.SampleRate * s.WaveFormat.Channels];
            double sum = 0; long count = 0; int n;
            while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < n; i++) sum += buffer[i] * buffer[i];
                count += n;
            }
            if (count == 0 || sum <= 0) return null;
            double rmsDb = 10 * Math.Log10(sum / count);
            return Math.Clamp(-16 - rmsDb, -12, 6);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.LogError(ex, "Loudness measure failed");
            return null;
        }
    }, ct);

    /// <summary>Output devices for the settings: (id, name).</summary>
    public static IReadOnlyList<(string Id, string Name)> Devices()
    {
        try
        {
            return new MMDeviceEnumerator().EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                .Select(d => (d.ID, d.FriendlyName)).ToList();
        }
        catch { return Array.Empty<(string, string)>(); }
    }

    public void Dispose()
    {
        try { _devices.UnregisterEndpointNotificationCallback(_watcher); } catch { }
        RemoveAll();
        try { _output?.Stop(); _output?.Dispose(); } catch { }
    }

    // ===== Building blocks =====

    /// <summary>
    /// One song in the mix: gain, fade in/out, end detection, seeking. Its own thread reads and decodes a few
    /// seconds ahead, so a slow network never blocks the sound output nor the interface.
    /// </summary>
    private sealed class Voice : ISampleProvider, IDisposable
    {
        private const int BufferSeconds = 8;
        /// <summary>Sound ready before the song starts: enough to not run dry at once.</summary>
        private const double ReadySeconds = 0.25;
        private readonly object _lock = new();
        private readonly float[] _ring = new float[Format.SampleRate * 2 * BufferSeconds];
        private readonly float _gain;
        private readonly TaskCompletionSource<byte[]?> _whole = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _head, _count;
        private double? _seek;
        /// <summary>Where the sound in the buffer starts in the song, and frames played since.</summary>
        private double _origin;
        private long _played;
        private float _level, _target = 1, _step;
        private bool _drained, _failed, _ended, _disposed;

        public Voice(string source, float gain, double startAt, bool song)
        {
            _gain = gain;
            if (startAt > 0) { _seek = startAt; _origin = startAt; }
            new Thread(() => Decode(source, song)) { IsBackground = true, Name = "Song decoder" }.Start(); // MTA, as Media Foundation wants
        }

        public event Action<Voice>? Finished;
        public WaveFormat WaveFormat => Format;
        /// <summary>Done when the first sound is there; fails when the source cannot be read.</summary>
        public Task Ready => _ready.Task;
        /// <summary>The complete file of a song on the web; null when it could not be had (or is not one).</summary>
        public Task<byte[]?> Whole => _whole.Task;
        /// <summary>Ended because the source failed, not because the song was over.</summary>
        public bool Failed { get { lock (_lock) return _failed; } }
        public double Position { get { lock (_lock) return _origin + (double)_played / Format.SampleRate; } }
        public double Duration { get; private set; }

        public void FadeIn(double seconds) { lock (_lock) { _level = 0; Ramp(1, seconds); } }
        public void FadeOut(double seconds) { lock (_lock) Ramp(0, seconds); }

        private void Ramp(float to, double seconds)
        {
            _target = to;
            double frames = Math.Max(1, seconds * Format.SampleRate);
            _step = (float)((to - _level) / frames);
        }

        /// <summary>Jumps at once (nothing to wait for: the decoder thread does the work).</summary>
        public void Seek(double seconds)
        {
            lock (_lock)
            {
                if (_disposed || _ended || _failed) return;
                if (Duration > 0) seconds = Math.Min(seconds, Duration - 0.5);
                _seek = _origin = Math.Max(0, seconds);
                _played = 0;
                _head = _count = 0;
                _drained = false;
                Monitor.PulseAll(_lock);
            }
        }

        private void Decode(string source, bool song)
        {
            PreciseReader? reader = null;
            try
            {
                var web = song ? WebAudioStream.OpenAsync(source).GetAwaiter().GetResult() : null;
                if (web != null) _ = web.Whole.ContinueWith(t => _whole.TrySetResult(t.Result), TaskScheduler.Default);
                else _whole.TrySetResult(null);
                reader = new PreciseReader(source, web);
                Duration = reader.TotalTime.TotalSeconds;
                var samples = Convert(reader);
                int format = reader.FormatVersion;
                var chunk = new float[Format.SampleRate / 10 * 2];
                while (true)
                {
                    double? seek;
                    lock (_lock)
                    {
                        while (!_disposed && _seek == null && (_drained || _ring.Length - _count < chunk.Length)) Monitor.Wait(_lock);
                        if (_disposed) return;
                        seek = _seek;
                        _seek = null;
                    }
                    if (seek is { } to) { reader.SeekTo(to); samples = Convert(reader); } // a new resampler: no sound left from before the jump
                    int n = samples.Read(chunk, 0, chunk.Length);
                    if (reader.FormatVersion != format) { format = reader.FormatVersion; samples = Convert(reader); }
                    lock (_lock)
                    {
                        if (_disposed) return;
                        if (_seek != null) continue; // jumped again meanwhile
                        for (int i = 0, at = (_head + _count) % _ring.Length; i < n; i++) { _ring[at] = chunk[i]; if (++at == _ring.Length) at = 0; }
                        _count += n;
                        if (n == 0) _drained = true;
                        if (_drained || _count >= ReadySeconds * Format.SampleRate * 2) _ready.TrySetResult();
                    }
                }
            }
            catch (Exception ex)
            {
                // A web stream dropped, expired or refused: what is decoded still plays, then the player is told.
                if (!_ready.TrySetException(ex)) Log.LogError(ex, "Audio source failed");
                lock (_lock) _drained = _failed = true;
            }
            finally
            {
                _ready.TrySetCanceled(); // disposed before it was ready
                _whole.TrySetResult(null);
                try { reader?.Dispose(); } catch { }
            }
        }

        private static ISampleProvider Convert(PreciseReader reader)
        {
            ISampleProvider s = reader.ToSampleProvider();
            if (s.WaveFormat.Channels == 1) s = new MonoToStereoSampleProvider(s);
            else if (s.WaveFormat.Channels > 2) s = new MultiplexingSampleProvider(new[] { s }, 2);
            return s.WaveFormat.SampleRate != Format.SampleRate ? new WdlResamplingSampleProvider(s, Format.SampleRate) : s;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            bool finish = false;
            int n;
            lock (_lock)
            {
                if (_disposed || _ended) return 0;
                n = Math.Min(count, _count) & ~1;
                for (int i = 0; i < n; i++)
                {
                    if (_step != 0 && (i & 1) == 0)
                    {
                        _level += _step;
                        if ((_step > 0 && _level >= _target) || (_step < 0 && _level <= _target)) { _level = _target; _step = 0; }
                    }
                    buffer[offset + i] = _ring[_head] * _level * _gain;
                    if (++_head == _ring.Length) _head = 0;
                }
                _count -= n;
                _played += n / 2;
                if ((n == 0 && _drained) || (_target == 0 && _level <= 0 && _step == 0)) _ended = finish = true;
                else if (n < count) { Array.Clear(buffer, offset + n, count - n); n = count; } // not decoded yet (slow network, jump): silence
                Monitor.PulseAll(_lock);
            }
            if (finish) Finished?.Invoke(this);
            return finish ? 0 : n;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true; // the decoder thread closes the source
                Monitor.PulseAll(_lock);
            }
        }
    }

    /// <summary>Equaliser on the whole mix (biquad filters per channel), swapped atomically.</summary>
    private sealed class Equalizer : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private volatile BiQuadFilter[][] _filters = Array.Empty<BiQuadFilter[]>();

        public Equalizer(ISampleProvider source) => _source = source;
        public WaveFormat WaveFormat => _source.WaveFormat;

        public void Apply(string preset, IReadOnlyList<double>? custom)
        {
            var bands = preset == EqPreset.Custom ? Core.Audio.GraphicEq.Bands(custom) : EqPreset.Bands(preset);
            float rate = Format.SampleRate;
            BiQuadFilter Make((char Kind, float Freq, float Q, float Db) b) => b.Kind switch
            {
                'L' => BiQuadFilter.LowShelf(rate, b.Freq, b.Q, b.Db),
                'H' when b.Db == 0 => BiQuadFilter.HighPassFilter(rate, b.Freq, b.Q),
                'H' => BiQuadFilter.HighShelf(rate, b.Freq, b.Q, b.Db),
                _ => BiQuadFilter.PeakingEQ(rate, b.Freq, b.Q, b.Db),
            };
            _filters = new[] { bands.Select(Make).ToArray(), bands.Select(Make).ToArray() };
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = _source.Read(buffer, offset, count);
            var f = _filters;
            if (f.Length == 2 && f[0].Length > 0)
                for (int i = 0; i < n; i++)
                {
                    var chain = f[i & 1];
                    float x = buffer[offset + i];
                    for (int k = 0; k < chain.Length; k++) x = chain[k].Transform(x);
                    buffer[offset + i] = x;
                }
            return n;
        }
    }

    /// <summary>Master volume and a soft limiter (no harsh clipping when a song or the EQ boosts).</summary>
    private sealed class MasterStage : ISampleProvider
    {
        private readonly ISampleProvider _source;
        public MasterStage(ISampleProvider source) => _source = source;
        public WaveFormat WaveFormat => _source.WaveFormat;
        public volatile float Gain = 0.25f;

        public int Read(float[] buffer, int offset, int count)
        {
            int n = _source.Read(buffer, offset, count);
            float g = Gain;
            for (int i = 0; i < n; i++)
            {
                float x = buffer[offset + i] * g;
                buffer[offset + i] = x is > 0.9f or < -0.9f ? MathF.Sign(x) * (0.9f + 0.1f * MathF.Tanh((MathF.Abs(x) - 0.9f) * 10)) : x;
            }
            return n;
        }
    }
}
