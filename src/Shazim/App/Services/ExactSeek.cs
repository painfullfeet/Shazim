using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Shazim.App.Services;

/// <summary>
/// Seeks in files made of fragments (SoundCloud's .m4a). Windows gives no length for them and starts again at the
/// beginning of the fragment, up to 10 s too early, without NAudio noticing. So: ask where it lands, go there,
/// then read on to the exact place.
/// </summary>
internal static class ExactSeek
{
    public static void Seek(MediaFoundationReader reader, string path, double seconds)
    {
        double total = reader.TotalTime.TotalSeconds;
        seconds = Math.Max(0, total > 0 ? Math.Min(seconds, total - 0.5) : seconds);
        if (total > 0 || !File.Exists(path) || LandingTime(path, seconds) is not { } start || start > seconds)
        {
            reader.CurrentTime = TimeSpan.FromSeconds(seconds);
            return;
        }
        // Just after the start: aiming exactly at it makes Windows fall back one more fragment.
        reader.CurrentTime = TimeSpan.FromSeconds(Math.Min(seconds, start + 0.01));
        var format = reader.WaveFormat;
        long skip = (long)((seconds - start) * format.SampleRate) * format.BlockAlign;
        var buffer = new byte[format.AverageBytesPerSecond / format.BlockAlign * format.BlockAlign];
        while (skip > 0 && reader.Read(buffer, 0, (int)Math.Min(skip, buffer.Length)) is > 0 and var n) skip -= n;
    }

    /// <summary>The time of the first sound Windows gives after a jump to <paramref name="seconds"/>; null past the end.</summary>
    private static double? LandingTime(string path, double seconds)
    {
        using var probe = new Probe(path);
        return probe.Land(seconds);
    }

    private sealed class Probe : MediaFoundationReader
    {
        private IMFSourceReader? _source;

        public Probe(string path) : base(path, new MediaFoundationReaderSettings { SingleReaderObject = true }) { }

        protected override IMFSourceReader CreateReader(MediaFoundationReaderSettings settings) => _source = base.CreateReader(settings);

        public double? Land(double seconds)
        {
            var position = PropVariant.FromLong((long)(seconds * 10_000_000)); // 100 ns units
            var ptr = Marshal.AllocHGlobal(Marshal.SizeOf(position));
            try
            {
                Marshal.StructureToPtr(position, ptr, false);
                _source!.SetCurrentPosition(Guid.Empty, ptr);
            }
            finally { Marshal.FreeHGlobal(ptr); }
            _source.ReadSample(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, out _, out _, out ulong time, out var sample);
            if (sample == null) return null;
            Marshal.ReleaseComObject(sample);
            return time / 10_000_000.0;
        }
    }
}
