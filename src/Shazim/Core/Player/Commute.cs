using Shazim.Core.Models;

namespace Shazim.Core.Player;

/// <summary>"Commute": songs that together last as long as the journey.</summary>
public static class Commute
{
    /// <summary>The songs whose lengths add up closest to <paramref name="seconds"/> without going over, in a random order. Songs of unknown length are left out.</summary>
    public static List<Track> Pick(IEnumerable<Track> tracks, int seconds, Random? random = null)
    {
        random ??= Random.Shared;
        seconds = Math.Clamp(seconds, 0, 4 * 3600);
        var pool = tracks.Where(t => t.DurationMs > 30_000).DistinctBy(t => t.Id).OrderBy(_ => random.Next()).Take(200).ToList();
        // first[s]: the song that first made a total of s seconds possible.
        var first = new int[seconds + 1];
        Array.Fill(first, -1);
        first[0] = pool.Count;
        int Length(int i) => (int)Math.Ceiling(pool[i].DurationMs / 1000.0);
        for (int i = 0; i < pool.Count && first[seconds] < 0; i++)
            for (int s = seconds, n = Length(i); s >= n; s--)
                if (first[s] < 0 && first[s - n] >= 0) first[s] = i;
        int total = seconds;
        while (first[total] < 0) total--;
        var picked = new List<Track>();
        for (; total > 0; total -= Length(first[total])) picked.Add(pool[first[total]]);
        return picked;
    }
}
