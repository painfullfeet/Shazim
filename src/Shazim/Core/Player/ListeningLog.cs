using System.Text.Json;
using Shazim.Core.Models;

namespace Shazim.Core.Player;

/// <summary>One listen in Shazim's player (10 seconds or more).</summary>
public sealed record Listen(string TrackId, string Artist, string Title, string ArtUrl, string Source, double Seconds, DateTime AtUtc);

/// <summary>A ranked line: name, seconds listened, number of listens.</summary>
public sealed record ListenRank(string Name, string Detail, double Seconds, int Count);

/// <summary>What the statistics page shows about listening.</summary>
public sealed class ListeningStats
{
    public double TotalSeconds { get; init; }
    public double WeekSeconds { get; init; }
    public int ListenCount { get; init; }
    public int DistinctTracks { get; init; }
    public IReadOnlyList<ListenRank> TopTracks { get; init; } = Array.Empty<ListenRank>();
    public IReadOnlyList<ListenRank> TopArtists { get; init; } = Array.Empty<ListenRank>();
    public IReadOnlyList<ListenRank> Sources { get; init; } = Array.Empty<ListenRank>();
    /// <summary>Minutes listened per day, oldest first (14 days).</summary>
    public IReadOnlyList<(DateTime Day, double Minutes)> LastDays { get; init; } = Array.Empty<(DateTime, double)>();
    public bool IsEmpty => ListenCount == 0;
}

/// <summary>
/// The player's listening history, kept on this PC only (one JSON line per listen, the oldest
/// dropped past 20,000 lines).
/// </summary>
public sealed class ListeningLog
{
    private const int MaxLines = 20000;
    private readonly string _file;
    private readonly object _lock = new();
    private List<Listen>? _all;

    public ListeningLog() : this(Path.Combine(AppPaths.DataDirectory, "listening.jsonl")) { }
    public ListeningLog(string file) => _file = file;

    public event EventHandler? Changed;

    public void Add(Listen listen)
    {
        if (listen.Seconds < 10) return;
        lock (_lock)
        {
            Load();
            _all!.Add(listen);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                if (_all.Count > MaxLines)
                {
                    _all.RemoveRange(0, _all.Count - MaxLines);
                    File.WriteAllLines(_file, _all.Select(l => JsonSerializer.Serialize(l)));
                }
                else File.AppendAllText(_file, JsonSerializer.Serialize(listen) + "\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<Listen> All() { lock (_lock) { Load(); return _all!.ToList(); } }

    private void Load()
    {
        if (_all != null) return;
        _all = new();
        try
        {
            if (!File.Exists(_file)) return;
            foreach (var line in File.ReadLines(_file))
            {
                if (line.Length < 2) continue;
                try { if (JsonSerializer.Deserialize<Listen>(line) is { } l) _all.Add(l); }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Totals and rankings at <paramref name="now"/> (local time).</summary>
    public ListeningStats Summarize(DateTime now) => Summarize(All(), now);

    public static ListeningStats Summarize(IReadOnlyList<Listen> all, DateTime now)
    {
        var weekStart = now.Date.AddDays(-6);
        var days = Enumerable.Range(0, 14).Select(i => now.Date.AddDays(i - 13)).ToList();
        var perDay = all.GroupBy(l => l.AtUtc.ToLocalTime().Date).ToDictionary(g => g.Key, g => g.Sum(l => l.Seconds) / 60);
        return new ListeningStats
        {
            TotalSeconds = all.Sum(l => l.Seconds),
            WeekSeconds = all.Where(l => l.AtUtc.ToLocalTime() >= weekStart).Sum(l => l.Seconds),
            ListenCount = all.Count,
            DistinctTracks = all.Select(l => (l.Artist + "\u0001" + l.Title).ToLowerInvariant()).Distinct().Count(),
            TopTracks = all.GroupBy(l => (l.Artist + "\u0001" + l.Title).ToLowerInvariant())
                .Select(g => new ListenRank(g.Last().Title, g.Last().Artist, g.Sum(l => l.Seconds), g.Count()))
                .OrderByDescending(r => r.Seconds).Take(5).ToList(),
            TopArtists = all.GroupBy(l => Services.TrackExtrasService.MainArtist(l.Artist).ToLowerInvariant())
                .Select(g => new ListenRank(Services.TrackExtrasService.MainArtist(g.Last().Artist), "", g.Sum(l => l.Seconds), g.Count()))
                .OrderByDescending(r => r.Seconds).Take(5).ToList(),
            Sources = all.GroupBy(l => string.IsNullOrEmpty(l.Source) ? "?" : l.Source)
                .Select(g => new ListenRank(g.Key, "", g.Sum(l => l.Seconds), g.Count()))
                .OrderByDescending(r => r.Seconds).ToList(),
            LastDays = days.Select(d => (d, perDay.TryGetValue(d, out var m) ? m : 0)).ToList(),
        };
    }

    public static Listen From(Track t, string source, double seconds) =>
        new(t.Id, t.Artist, t.Title, t.AlbumArtUrl, source, Math.Round(seconds, 1), DateTime.UtcNow);
}
