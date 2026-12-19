using Shazim.Core.Models;

namespace Shazim.Core.Library;

/// <summary>Reorders a playlist by tempo: a smooth chain (each song close to the previous one) or slow to fast.</summary>
public static class PlaylistOrder
{
    /// <summary>Distance between two tempos, half/double time counting as close (a 70 BPM ballad mixes with 140).</summary>
    public static double Distance(double a, double b)
    {
        static double Gap(double x, double y) => Math.Abs(x - y) / Math.Max(x, y);
        return Math.Min(Gap(a, b), Math.Min(Gap(a * 2, b), Gap(a, b * 2)) + 0.02);
    }

    /// <summary>
    /// Smooth chain: starts with the slowest song, then always takes the closest tempo among the songs left.
    /// Songs without a tempo keep their order at the end.
    /// </summary>
    public static List<Track> Smooth(IReadOnlyList<Track> tracks, Func<Track, double?> bpmOf)
    {
        var known = tracks.Select(t => (t, bpm: bpmOf(t))).Where(x => x.bpm is > 30).Select(x => (x.t, bpm: x.bpm!.Value)).ToList();
        var unknown = tracks.Where(t => bpmOf(t) is not > 30).ToList();
        var result = new List<Track>();
        if (known.Count > 0)
        {
            var current = known.OrderBy(x => x.bpm).First();
            known.Remove(current);
            result.Add(current.t);
            while (known.Count > 0)
            {
                var c = current.bpm;
                var nextOne = known.OrderBy(x => Distance(c, x.bpm)).ThenBy(x => x.bpm).First();
                known.Remove(nextOne);
                result.Add(nextOne.t);
                current = nextOne;
            }
        }
        result.AddRange(unknown);
        return result;
    }

    /// <summary>Slow to fast; songs without a tempo at the end in their order.</summary>
    public static List<Track> Rising(IReadOnlyList<Track> tracks, Func<Track, double?> bpmOf) =>
        tracks.Select((t, i) => (t, i, bpm: bpmOf(t))).OrderBy(x => x.bpm is > 30 ? 0 : 1).ThenBy(x => x.bpm ?? 0).ThenBy(x => x.i).Select(x => x.t).ToList();
}
