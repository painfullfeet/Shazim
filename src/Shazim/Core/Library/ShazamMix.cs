using Shazim.Core.Models;

namespace Shazim.Core.Library;

/// <summary>
/// A playlist made of the songs Shazim found during a stretch of time (tonight, this week…),
/// in the order they were found, each song once.
/// </summary>
public static class ShazamMix
{
    /// <summary>Periods offered: "night" (since 6 PM, or the evening before when it's early morning), "today", "week", "month".</summary>
    public static readonly string[] Periods = { "night", "today", "week", "month" };

    /// <summary>Start of the period, in local time.</summary>
    public static DateTime Start(string period, DateTime localNow) => period switch
    {
        // Before noon, "tonight" is the evening that just ended.
        "night" => (localNow.Hour < 12 ? localNow.Date.AddDays(-1) : localNow.Date).AddHours(18),
        "today" => localNow.Date,
        "week" => localNow.Date.AddDays(-6),
        _ => localNow.Date.AddDays(-29),
    };

    /// <summary>The songs found since <paramref name="fromLocal"/>, oldest first, without repeats.</summary>
    public static List<Track> Build(IEnumerable<Detection> detections, IReadOnlyDictionary<string, Track> tracksById, DateTime fromLocal)
    {
        var fromUtc = fromLocal.ToUniversalTime();
        var seen = new HashSet<string>();
        var result = new List<Track>();
        foreach (var d in detections.Where(d => d.DetectedAt >= fromUtc).OrderBy(d => d.DetectedAt))
        {
            if (!tracksById.TryGetValue(d.TrackId, out var track)) continue;
            if (seen.Add(PlaylistService.KeyOf(track))) result.Add(track);
        }
        return result;
    }
}
