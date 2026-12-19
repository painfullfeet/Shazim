using System.Text.Json;
using Shazim.Core.Catalog;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Services;

/// <summary>Suggestions for the Search page, and the artists they were drawn from.</summary>
public sealed record Suggestions(IReadOnlyList<Track> Tracks, IReadOnlyList<string> BasedOn);

/// <summary>
/// "For you": tracks picked from what the user listened to lately (recent Shazams, likes, the player).
/// Favourite artists give their other songs; Deezer's public "related artists" (free, no key) give
/// new discoveries. Only artist names are sent. Tracks already in the library are left out.
/// </summary>
public sealed class SuggestionService
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);
    private readonly CatalogSearchService _catalog;
    private readonly LibraryService _library;
    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<SuggestionService> _logger;
    private readonly List<Track> _played = new();
    private Suggestions? _cached;
    private DateTime _cachedAt;

    private readonly MusicBrainzService? _brainz;

    public SuggestionService(CatalogSearchService catalog, LibraryService library, IAppHttpClientFactory http, ILogger<SuggestionService> logger,
        MusicBrainzService? brainz = null)
    {
        _brainz = brainz;
        _catalog = catalog;
        _library = library;
        _http = http;
        _logger = logger;
    }

    /// <summary>The player tells what was listened to (counts as a recent listen).</summary>
    public void NotePlayed(Track track)
    {
        lock (_played)
        {
            _played.RemoveAll(t => t.Id == track.Id);
            _played.Insert(0, track);
            if (_played.Count > 30) _played.RemoveRange(30, _played.Count - 30);
        }
    }

    public void Invalidate() => _cached = null;

    /// <summary>0 = only the artists the user knows, 1 = mostly new artists (the "familiar ↔ discovery" slider).</summary>
    public Func<double> Discovery { get; set; } = () => 0.5;

    /// <summary>Artists the user asked never to be suggested (main artist names, any case).</summary>
    public Func<IReadOnlyCollection<string>> Blocked { get; set; } = () => Array.Empty<string>();

    /// <summary>How many songs per known artist, per related artist, and how many related artists, for a slider value.</summary>
    public static (int PerKnown, int PerRelated, int RelatedArtists) Plan(double discovery)
    {
        var d = Math.Clamp(double.IsNaN(discovery) ? 0.5 : discovery, 0, 1);
        int perKnown = (int)Math.Round(3 * (1 - d));
        int perRelated = (int)Math.Round(3 * d);
        int related = d <= 0 ? 0 : 4 + (int)Math.Round(8 * d);
        if (perKnown == 0 && perRelated == 0) perKnown = 1;
        return (perKnown, perRelated, related);
    }

    /// <summary>True when the track's main artist is one the user blocked.</summary>
    public static bool IsBlocked(string artist, IReadOnlyCollection<string> blocked)
    {
        if (blocked.Count == 0) return false;
        var main = TrackExtrasService.MainArtist(artist);
        return blocked.Any(b => string.Equals(b.Trim(), main, StringComparison.OrdinalIgnoreCase) || string.Equals(b.Trim(), artist.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public async Task<Suggestions> GetAsync(CancellationToken ct = default)
    {
        if (_cached is { } c && DateTime.UtcNow - _cachedAt < KeepFor) return c;
        var all = await _library.GetAllAsync().ConfigureAwait(false);
        List<Track> played;
        lock (_played) played = _played.ToList();

        // Artists weighted by how recent and how often they were heard, likes count double.
        var now = DateTime.UtcNow;
        var weights = new Dictionary<string, (string Name, double W)>();
        void Add(string artist, double w)
        {
            var name = TrackExtrasService.MainArtist(artist);
            if (string.IsNullOrWhiteSpace(name)) return;
            var key = name.ToLowerInvariant();
            weights[key] = weights.TryGetValue(key, out var e) ? (e.Name, e.W + w) : (name, w);
        }
        foreach (var t in all)
        {
            var last = t.LastDetectedAt ?? t.UpdatedAt;
            double recency = 1 / (1 + Math.Max(0, (now - last).TotalDays) / 7);
            Add(t.Artist, recency * (1 + Math.Min(t.DetectionCount, 10) * 0.2) * (t.IsFavorite ? 2 : 1));
        }
        for (int i = 0; i < played.Count; i++) Add(played[i].Artist, 2.0 / (1 + i * 0.3));

        var blocked = Blocked();
        var plan = Plan(Discovery());
        var seeds = weights.Values.Where(x => !IsBlocked(x.Name, blocked)).OrderByDescending(x => x.W).Take(4).Select(x => x.Name).ToList();
        if (seeds.Count == 0) return new Suggestions(Array.Empty<Track>(), Array.Empty<string>());

        var known = new HashSet<string>(all.Select(Key));
        foreach (var t in played) known.Add(Key(t));
        var picks = new List<Track>();
        var seen = new HashSet<string>(known);

        // 1. Other songs by the artists heard lately (how many depends on the slider).
        var byArtist = plan.PerKnown > 0
            ? await Task.WhenAll(seeds.Select(a => SearchArtistAsync(a, ct))).ConfigureAwait(false)
            : Array.Empty<List<Track>>();
        // 2. Related artists (Deezer), for discovery.
        var related = plan.RelatedArtists == 0 ? new List<string>() :
            (await Task.WhenAll(seeds.Take(3).Select(a => RelatedAsync(a, ct))).ConfigureAwait(false))
            .SelectMany(r => r).Where(r => !weights.ContainsKey(r.ToLowerInvariant()) && !IsBlocked(r, blocked))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(plan.RelatedArtists).ToList();
        var byRelated = await Task.WhenAll(related.Select(a => SearchArtistAsync(a, ct))).ConfigureAwait(false);

        // Interleave: favourite artists first, discoveries woven in.
        var lists = byArtist.Select(l => l.Take(plan.PerKnown)).Concat(byRelated.Select(l => l.Take(Math.Max(1, plan.PerRelated))))
            .Select(l => l.Where(t => !IsBlocked(t.Artist, blocked)).ToList()).ToList();
        for (int round = 0; round < 3; round++)
            foreach (var l in lists)
                if (round < l.Count && seen.Add(Key(l[round]))) picks.Add(l[round]);

        var result = new Suggestions(picks.Take(24).ToList(), seeds);
        if (picks.Count > 0) { _cached = result; _cachedAt = DateTime.UtcNow; }
        return result;
    }

    private static string Key(Track t) =>
        (TrackExtrasService.MainArtist(t.Artist) + "\u0001" + TrackExtrasService.CleanTitle(t.Title)).ToLowerInvariant();

    /// <summary>Songs whose main artist is <paramref name="artist"/>, most popular first (catalogue order), one per title.</summary>
    private async Task<List<Track>> SearchArtistAsync(string artist, CancellationToken ct)
    {
        try
        {
            var found = await _catalog.SearchAsync(artist, ct).ConfigureAwait(false);
            return found.Where(t => TrackExtrasService.MainArtist(t.Artist).Equals(artist, StringComparison.OrdinalIgnoreCase))
                        .GroupBy(Key).Select(g => g.First()).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new();
        }
    }

    /// <summary>
    /// Artists listeners also play: ListenBrainz first (open listening data from millions of
    /// listens), Deezer's related artists when ListenBrainz has nothing.
    /// </summary>
    private async Task<List<string>> RelatedAsync(string artist, CancellationToken ct)
    {
        if (_brainz != null && (await _brainz.SimilarArtistsAsync(artist, ct).ConfigureAwait(false)) is { Count: > 0 } lb) return lb.Take(3).ToList();
        return await DeezerRelatedAsync(artist, ct).ConfigureAwait(false);
    }

    private async Task<List<string>> DeezerRelatedAsync(string artist, CancellationToken ct)
    {
        try
        {
            var client = _http.CreateClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var search = await client.GetStringAsync("https://api.deezer.com/search/artist?limit=1&q=" + Uri.EscapeDataString(artist), timeout.Token).ConfigureAwait(false);
            using var s = JsonDocument.Parse(search);
            if (!s.RootElement.TryGetProperty("data", out var data) || data.GetArrayLength() == 0) return new();
            var first = data[0];
            var name = first.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (!name.Equals(artist, StringComparison.OrdinalIgnoreCase) || !first.TryGetProperty("id", out var id)) return new();
            var rel = await client.GetStringAsync($"https://api.deezer.com/artist/{id.GetInt64()}/related?limit=6", timeout.Token).ConfigureAwait(false);
            using var r = JsonDocument.Parse(rel);
            if (!r.RootElement.TryGetProperty("data", out var list) || list.ValueKind != JsonValueKind.Array) return new();
            return list.EnumerateArray().Select(a => a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "").Where(a => a.Length > 0).Take(3).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            _logger.LogInformation("Related artists unavailable: {Message}", ex.Message);
            return new();
        }
    }
}
