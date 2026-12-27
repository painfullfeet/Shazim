using System.Diagnostics;
using Android.Media;
using Shazim.Core.Audio;
using Shazim.Core.Interfaces;

namespace Kelzik;

/// <summary>The phone's microphone, for the shared recognition.</summary>
public sealed class Microphone : IAudioCaptureService
{
    public Task<IReadOnlyList<AudioDevice>> GetDevicesAsync() =>
        Task.FromResult<IReadOnlyList<AudioDevice>>(new[] { new AudioDevice(AudioDevice.DefaultMicId, "Micro", true) });

    public ICaptureSession StartSession(string deviceId) => new Session();

    private sealed class Session : ICaptureSession
    {
        private const int Rate = 44100; // the only rate every phone has
        private readonly float[] _ring = new float[Rate * 24]; // more than the longest listening
        private readonly object _lock = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly AudioRecord _record;
        private readonly Thread _thread;
        private volatile bool _stop;
        private volatile float _level;
        private long _count;

        public Session()
        {
            int size = Math.Max(AudioRecord.GetMinBufferSize(Rate, ChannelIn.Mono, Encoding.Pcm16bit), 0);
            if (size == 0) throw new AudioCaptureException("No microphone");
            // This source comes without the noise reduction made for calls, which eats music.
            try { _record = new AudioRecord(AudioSource.VoiceRecognition, Rate, ChannelIn.Mono, Encoding.Pcm16bit, size * 4); }
            catch (Java.Lang.Exception ex) { throw new AudioCaptureException("Microphone refused", ex); }
            try
            {
                if (_record.State != State.Initialized) throw new AudioCaptureException("Microphone not available");
                _record.StartRecording();
                if (_record.RecordingState != RecordState.Recording) throw new AudioCaptureException("Microphone busy");
            }
            catch (Exception ex)
            {
                _record.Release();
                if (ex is AudioCaptureException) throw;
                throw new AudioCaptureException("Microphone not available", ex);
            }
            _thread = new Thread(Read) { IsBackground = true, Name = "Microphone" };
            _thread.Start();
        }

        private void Read()
        {
            var buffer = new short[Rate / 20];
            while (!_stop)
            {
                int n = _record.Read(buffer, 0, buffer.Length);
                if (n <= 0) { if (n < 0) return; continue; }
                double sum = 0;
                lock (_lock)
                    for (int i = 0; i < n; i++)
                    {
                        float v = buffer[i] / 32768f;
                        _ring[_count++ % _ring.Length] = v;
                        sum += v * v;
                    }
                _level = (float)Math.Sqrt(sum / n);
            }
        }

        public TimeSpan Elapsed => _clock.Elapsed;
        public TimeSpan Captured { get { lock (_lock) return TimeSpan.FromSeconds((double)_count / Rate); } }
        public float Level => _level;
        public string DeviceName => "Micro";

        public AudioClip Snapshot(TimeSpan maxLength)
        {
            lock (_lock)
            {
                int n = (int)Math.Min(Math.Min(_count, _ring.Length), (long)(maxLength.TotalSeconds * Rate));
                var samples = new float[n];
                for (int i = 0; i < n; i++) samples[i] = _ring[(_count - n + i) % _ring.Length];
                return new AudioClip(samples, Rate, 1);
            }
        }

        public void Dispose()
        {
            if (_stop) return;
            _stop = true;
            _thread.Join(500);
            try { _record.Stop(); } catch (Java.Lang.IllegalStateException) { }
            _record.Release();
        }
    }
}
