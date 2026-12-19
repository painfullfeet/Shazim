using Shazim.Core.Models;
using Shazim.Core.Player;

namespace Shazim.Core.Services;

/// <summary>"Your year in Shazim": the songs found and listened to during one calendar year.</summary>
public sealed class YearRecap
{
    public int Year { get; init; }
    public int ShazamCount { get; init; }
    public int SongCount { get; init; }
    public int ArtistCount { get; init; }
    /// <summary>Minutes listened in Shazim's player.</summary>
    public double ListenMinutes { get; init; }
    public IReadOnlyList<TrackCount> TopTracks { get; init; } = Array.Empty<TrackCount>();
    public IReadOnlyList<NamedCount> TopArtists { get; init; } = Array.Empty<NamedCount>();
    public string? TopGenre { get; init; }
    public string? TopApp { get; init; }
    /// <summary>Month (1–12) with the most Shazams, 0 when none.</summary>
    public int BusiestMonth { get; init; }
    /// <summary>Hour of the day (0–23) with the most Shazams, -1 when none.</summary>
    public int FavoriteHour { get; init; } = -1;
    public Detection? FirstOfYear { get; init; }
    public bool IsEmpty => ShazamCount == 0 && ListenMinutes < 1;

    /// <summary>Year whose recap makes sense now: this one, or last year during the first two weeks of January.</summary>
    public static int DefaultYear(DateTime localNow) => localNow.Month == 1 && localNow.Day <= 14 ? localNow.Year - 1 : localNow.Year;

    public static YearRecap Compute(int year, IEnumerable<Detection> detections, IReadOnlyDictionary<string, Track> tracksById, IEnumerable<Listen> listens)
    {
        static DateTime Local(DateTime d) => d.Kind == DateTimeKind.Local ? d : d.ToLocalTime();
        var inYear = detections.Where(d => Local(d.DetectedAt).Year == year).OrderBy(d => d.DetectedAt).ToList();
        Track TrackOf(Detection d) => d.Track ?? (tracksById.TryGetValue(d.TrackId, out var t) ? t : new Track { Id = d.TrackId });

        var topTracks = inYear.GroupBy(d => d.TrackId)
            .Select(g => new TrackCount(TrackOf(g.First()), g.Count()))
            .Where(x => !string.IsNullOrWhiteSpace(x.Track.Title))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Track.Title, StringComparer.OrdinalIgnoreCase)
            .Take(5).ToList();
        var artists = inYear.Select(d => TrackOf(d).Artist).Where(a => !string.IsNullOrWhiteSpace(a))
            .GroupBy(a => a.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new NamedCount(g.Key, g.Count()))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        string? Most(IEnumerable<string> values) => values.Where(v => !string.IsNullOrWhiteSpace(v))
            .GroupBy(v => v, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

        return new YearRecap
        {
            Year = year,
            ShazamCount = inYear.Count,
            SongCount = inYear.Select(d => d.TrackId).Distinct().Count(),
            ArtistCount = artists.Count,
            ListenMinutes = Math.Round(listens.Where(l => Local(l.AtUtc).Year == year).Sum(l => l.Seconds) / 60),
            TopTracks = topTracks,
            TopArtists = artists.Take(5).ToList(),
            TopGenre = Most(inYear.Select(d => TrackOf(d).Genre)),
            TopApp = Most(inYear.Select(SourceApps.Of)),
            BusiestMonth = inYear.Count == 0 ? 0 : inYear.GroupBy(d => Local(d.DetectedAt).Month).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key,
            FavoriteHour = inYear.Count == 0 ? -1 : inYear.GroupBy(d => Local(d.DetectedAt).Hour).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key,
            FirstOfYear = inYear.FirstOrDefault() is { } first ? new Detection { TrackId = first.TrackId, DetectedAt = first.DetectedAt, Track = TrackOf(first) } : null,
        };
    }
}
