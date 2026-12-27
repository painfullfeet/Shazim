using System.IO;
using System.Runtime.InteropServices;
using NAudio.MediaFoundation;
using NAudio.Wave;
using ReaderSettings = NAudio.Wave.MediaFoundationReader.MediaFoundationReaderSettings;

namespace Shazim.App.Services;

/// <summary>
/// Reads a file or a web stream and lands exactly where asked. Windows only jumps to the start of a fragment
/// (up to 10 s too early in YouTube's and SoundCloud's .m4a, so a small jump forward went back to the start of
/// the song) and NAudio does not notice. Here the time Windows gives with each piece of sound is used: what comes
/// before the place asked is skipped, and <see cref="Position"/> is always the real one.
/// Use it from one thread (MTA) only.
/// </summary>
internal sealed class PreciseReader : WaveStream
{
    private IMFSourceReader _source = null!;
    private byte[] _pending = Array.Empty<byte>();
    private int _offset, _count;
    private long _position;
    private double? _target;
    private WaveFormat? _format;

    private readonly MediaFoundationReader _inner;
    private readonly Stream? _stream;

    /// <summary>Reads <paramref name="stream"/> when given (closed with the reader), else the file or address.</summary>
    public PreciseReader(string path, Stream? stream = null)
    {
        _stream = stream;
        var one = new ReaderSettings { SingleReaderObject = true };
        _inner = stream != null ? new FromStream(stream, one, r => _source = r) : new FromPath(path, one, r => _source = r);
    }

    // NAudio opens the source; these two only keep hold of Windows' reader.
    private sealed class FromPath : MediaFoundationReader
    {
        [ThreadStatic] private static Action<IMFSourceReader>? _opened; // CreateReader runs inside the base constructor
        public FromPath(string path, ReaderSettings s, Action<IMFSourceReader> opened) : base(Pass(path, opened), s) { }
        private static string Pass(string path, Action<IMFSourceReader> opened) { _opened = opened; return path; }
        protected override IMFSourceReader CreateReader(ReaderSettings s) { var r = base.CreateReader(s); _opened!(r); return r; }
    }

    private sealed class FromStream : StreamMediaFoundationReader
    {
        [ThreadStatic] private static Action<IMFSourceReader>? _opened;
        public FromStream(Stream stream, ReaderSettings s, Action<IMFSourceReader> opened) : base(Pass(stream, opened), s) { }
        private static Stream Pass(Stream stream, Action<IMFSourceReader> opened) { _opened = opened; return stream; }
        protected override IMFSourceReader CreateReader(ReaderSettings s) { var r = base.CreateReader(s); _opened!(r); return r; }
    }

    protected override void Dispose(bool disposing)
    {
        _inner.Dispose();
        _stream?.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Goes up when the stream changes its sample rate or channels (web radios do, a moment after the start).</summary>
    public int FormatVersion { get; private set; }
    public override WaveFormat WaveFormat => _format ?? _inner.WaveFormat;
    public override long Length => _inner.Length;

    /// <summary>Bytes of sound since the start of the song.</summary>
    public override long Position
    {
        get => _position;
        set => SeekTo((double)value / WaveFormat.AverageBytesPerSecond);
    }

    public void SeekTo(double seconds)
    {
        double total = TotalTime.TotalSeconds;
        seconds = Math.Max(0, total > 0 ? Math.Min(seconds, total - 0.5) : seconds);
        var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<NAudio.CoreAudioApi.Interfaces.PropVariant>());
        try
        {
            Marshal.StructureToPtr(NAudio.CoreAudioApi.Interfaces.PropVariant.FromLong((long)(seconds * 10_000_000)), ptr, false); // 100 ns units
            _source.SetCurrentPosition(Guid.Empty, ptr);
        }
        finally { Marshal.FreeHGlobal(ptr); }
        _count = 0;
        _target = seconds;
        _position = Align(seconds * WaveFormat.AverageBytesPerSecond);
    }

    private long Align(double bytes) => (long)bytes / WaveFormat.BlockAlign * WaveFormat.BlockAlign;

    public override int Read(byte[] buffer, int offset, int count)
    {
        int done = 0;
        while (done < count)
        {
            if (_count == 0 && !NextSample()) break;
            int n = Math.Min(count - done, _count);
            Array.Copy(_pending, _offset, buffer, offset + done, n);
            _offset += n;
            _count -= n;
            done += n;
        }
        _position += done;
        return done;
    }

    private bool NextSample()
    {
        while (true)
        {
            _source.ReadSample(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, out _, out var flags, out ulong time, out var sample);
            if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) != 0 || (flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ERROR) != 0)
            {
                if (sample != null) Marshal.ReleaseComObject(sample);
                return false;
            }
            if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) != 0)
            {
                _source.GetCurrentMediaType(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, out var type);
                var now = new MediaType(type);
                var old = WaveFormat;
                if (now.SampleRate != old.SampleRate || now.ChannelCount != old.Channels)
                {
                    _format = new WaveFormat(now.SampleRate, old.BitsPerSample, now.ChannelCount);
                    FormatVersion++;
                }
            }
            if (sample == null) continue; // a gap in the stream
            sample.ConvertToContiguousBuffer(out var data);
            data.Lock(out var p, out _, out int length);
            if (_pending.Length < length) _pending = new byte[length];
            Marshal.Copy(p, _pending, 0, length);
            data.Unlock();
            Marshal.ReleaseComObject(data);
            Marshal.ReleaseComObject(sample);

            _offset = 0;
            _count = length;
            if (_target is not { } target) return length > 0 || NextSample();

            // After a jump: leave out what comes before the place asked.
            long early = Align((target - time / 10_000_000.0) * WaveFormat.AverageBytesPerSecond);
            if (early >= length) { _count = 0; continue; }
            _target = null;
            if (early > 0) { _offset = (int)early; _count -= (int)early; }
            else _position = Align(time / 10_000_000.0 * WaveFormat.AverageBytesPerSecond);
            return true;
        }
    }
}
