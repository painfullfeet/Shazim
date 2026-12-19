using Shazim.Core.Models;

namespace Shazim.Core.Library;

/// <summary>
/// "Blend with a friend": one playlist from two libraries (the user's and a friend's Shazim export).
/// Songs both love come first, then the favourites of each, taken in turns. Everything stays on the PC.
/// </summary>
public static class Blend
{
    public sealed record Result(List<Track> Tracks, int Common);

    /// <summary>How much a person likes a song: times found, plus a bonus for a like.</summary>
    public static double Score(Track t, int detections) => Math.Max(detections, t.DetectionCount) + (t.IsFavorite ? 3 : 0) + 0.5;

    /// <summary>
    /// Builds the blend. <paramref name="friendDetections"/> counts the friend's listens per track id (the export
    /// carries them as detections). At most <paramref name="max"/> songs, each song once.
    /// </summary>
    public static Result Build(IEnumerable<Track> mine, IEnumerable<Track> friend, IReadOnlyDictionary<string, int> friendDetections, int max = 50)
    {
        var my = Rank(mine.Select(t => (t, Score(t, 0))));
        var their = Rank(friend.Select(t => (t, Score(t, friendDetections.TryGetValue(t.Id, out var n) ? n : 0))));

        var result = new List<Track>();
        var used = new HashSet<string>();
        // 1. In both libraries, most loved by the two together first.
        var common = my.Keys.Intersect(their.Keys).OrderByDescending(k => my[k].Score + their[k].Score).ToList();
        foreach (var k in common.Take(max / 2))
            if (used.Add(k)) result.Add(my[k].Track);

        // 2. Each one's favourites, in turns, to discover the other's taste.
        var mineLeft = my.Where(kv => !used.Contains(kv.Key)).OrderByDescending(kv => kv.Value.Score).Select(kv => kv.Value.Track).ToList();
        var theirsLeft = their.Where(kv => !used.Contains(kv.Key)).OrderByDescending(kv => kv.Value.Score).Select(kv => kv.Value.Track).ToList();
        for (int i = 0; result.Count < max && (i < mineLeft.Count || i < theirsLeft.Count); i++)
        {
            if (i < theirsLeft.Count && result.Count < max && used.Add(PlaylistService.KeyOf(theirsLeft[i]))) result.Add(theirsLeft[i]);
            if (i < mineLeft.Count && result.Count < max && used.Add(PlaylistService.KeyOf(mineLeft[i]))) result.Add(mineLeft[i]);
        }
        return new Result(result, common.Count);
    }

    private static Dictionary<string, (Track Track, double Score)> Rank(IEnumerable<(Track Track, double Score)> items)
    {
        var map = new Dictionary<string, (Track Track, double Score)>();
        foreach (var (t, s) in items)
        {
            if (string.IsNullOrWhiteSpace(t.Title)) continue;
            var k = PlaylistService.KeyOf(t);
            map[k] = map.TryGetValue(k, out var e) ? (e.Track, e.Score + s) : (t, s);
        }
        return map;
    }
}
