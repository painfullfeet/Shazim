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

    /// <summary>Part of the day of a local time: "morning" (5–12 h), "afternoon" (12–18 h), "evening" (18–23 h) or "night".</summary>
    public static string PartOfDay(DateTime local) => local.Hour switch
    {
        >= 5 and < 12 => "morning",
        >= 12 and < 18 => "afternoon",
        >= 18 and < 23 => "evening",
        _ => "night",
    };

    public static bool IsWeekend(DateTime local) => local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    /// <summary>Hours between two times of day, around the clock (23 h and 1 h are 2 hours apart).</summary>
    public static double HoursApart(DateTime a, DateTime b)
    {
        var d = Math.Abs(a.TimeOfDay.TotalHours - b.TimeOfDay.TotalHours);
        return Math.Min(d, 24 - d);
    }

    /// <summary>
    /// "For this moment": the songs most often found around this hour (±2 h), on the same kind of day
    /// (week or weekend), over the last 6 months. Likes count a bit more. Falls back to any day when too few.
    /// </summary>
    public static List<Track> ForMoment(IEnumerable<Detection> detections, IReadOnlyDictionary<string, Track> tracksById, DateTime localNow, int max = 40)
    {
        var since = localNow.AddDays(-182).ToUniversalTime();
        var near = detections.Where(d => d.DetectedAt >= since)
                             .Select(d => (d, local: d.DetectedAt.Kind == DateTimeKind.Local ? d.DetectedAt : DateTime.SpecifyKind(d.DetectedAt, DateTimeKind.Utc).ToLocalTime()))
                             .Where(x => HoursApart(x.local, localNow) <= 2)
                             .ToList();
        var sameKind = near.Where(x => IsWeekend(x.local) == IsWeekend(localNow)).ToList();
        var pool = sameKind.Select(x => x.d.TrackId).Distinct().Count() >= 8 ? sameKind : near;

        var scores = new Dictionary<string, (Track Track, double Score)>();
        foreach (var (d, local) in pool)
        {
            if (!tracksById.TryGetValue(d.TrackId, out var track)) continue;
            var key = PlaylistService.KeyOf(track);
            double w = 1 + (2 - HoursApart(local, localNow)) / 4; // closer to now counts more (1 .. 1.5)
            scores[key] = scores.TryGetValue(key, out var e) ? (e.Track, e.Score + w) : (track, w * (track.IsFavorite ? 1.5 : 1));
        }
        return scores.Values.OrderByDescending(x => x.Score).ThenBy(x => x.Track.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                     .Take(max).Select(x => x.Track).ToList();
    }
}
