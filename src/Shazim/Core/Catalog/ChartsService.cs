using System.Globalization;
using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;
using Shazim.Core.Recognition;

namespace Shazim.Core.Catalog;

/// <summary>
/// The most played songs of a country right now, from Apple's public chart feeds (free, no key, no
/// account; only the country code is sent). Each chart is kept in memory for three hours.
/// Network errors are thrown (<see cref="HttpRequestException"/>, <see cref="TaskCanceledException"/>).
/// </summary>
public sealed class ChartsService
{
    /// <summary>Countries offered in the picker (Apple storefronts), the user's own is added when missing.</summary>
    public static readonly string[] Countries =
    {
        "FR", "BE", "CH", "CA", "US", "GB", "IE", "DE", "AT", "ES", "PT", "IT", "NL", "SE", "NO", "DK", "FI", "PL",
        "BR", "MX", "AR", "CO", "CL", "JP", "KR", "AU", "IN", "ZA", "MA", "SN", "CI", "TR"
    };

    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(3);
    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<ChartsService> _logger;
    private readonly Dictionary<string, (DateTime At, List<Track> Tracks)> _cache = new();

    public ChartsService(IAppHttpClientFactory http, ILogger<ChartsService> logger)
    {
        _http = http;
        _logger = logger;
    }

    /// <summary>The user's country (two letters), France when Windows does not tell.</summary>
    public static string HomeCountry()
    {
        try
        {
            var c = RegionInfo.CurrentRegion.TwoLetterISORegionName;
            return c.Length == 2 && c.All(char.IsAsciiLetter) ? c.ToUpperInvariant() : "FR";
        }
        catch (ArgumentException) { return "FR"; }
    }

    /// <summary>Top songs of the country (up to 100), best first.</summary>
    public async Task<List<Track>> TopAsync(string country, int count = 100, CancellationToken ct = default)
    {
        country = (country ?? "").Trim().ToLowerInvariant();
        if (country.Length != 2 || !country.All(char.IsAsciiLetter)) country = HomeCountry().ToLowerInvariant();
        count = Math.Clamp(count, 10, 100);
        var key = country + count;
        lock (_cache)
            if (_cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < KeepFor) return hit.Tracks.Select(t => t.Clone()).ToList();

        var url = $"https://rss.marketingtools.apple.com/api/v2/{country}/music/most-played/{count}/songs.json";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var r = await _http.CreateClient().GetAsync(url, timeout.Token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        var tracks = Parse(await r.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
        _logger.LogDebug("Chart {Country}: {Count} songs", country, tracks.Count);
        if (tracks.Count > 0)
            lock (_cache) _cache[key] = (DateTime.UtcNow, tracks);
        return tracks.Select(t => t.Clone()).ToList();
    }

    /// <summary>Reads a chart feed. Untrusted: only https links are kept.</summary>
    public static List<Track> Parse(string json)
    {
        var list = new List<Track>();
        if (string.IsNullOrWhiteSpace(json) || json.Length > 5_000_000) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("feed", out var feed) || feed.ValueKind != JsonValueKind.Object ||
                !feed.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return list;
            var seen = new HashSet<string>();
            foreach (var e in results.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string id = Str(e, "id"), title = Str(e, "name"), artist = Str(e, "artistName");
                if (id.Length == 0 || !id.All(char.IsAsciiDigit) || title.Length == 0 || artist.Length == 0) continue;
                if (!seen.Add(id)) continue;
                var art = ShazamRecognitionService.HttpsOnly(Str(e, "artworkUrl100"));
                if (art.Length > 0) art = art.Replace("100x100bb", "600x600bb", StringComparison.Ordinal);
                var release = Str(e, "releaseDate");
                string genre = "";
                if (e.TryGetProperty("genres", out var genres) && genres.ValueKind == JsonValueKind.Array)
                    genre = genres.EnumerateArray().Select(g => g.ValueKind == JsonValueKind.Object ? Str(g, "name") : "")
                                  .FirstOrDefault(n => n.Length > 0 && n != "Music" && n != "Musique") ?? "";
                var track = new Track
                {
                    Id = "itunes:" + id, // same id as the Search page: a like is the same song
                    Title = title,
                    Artist = artist,
                    AlbumArtUrl = art,
                    Genre = genre,
                    ReleaseYear = release.Length >= 4 && release[..4].All(char.IsAsciiDigit) ? release[..4] : "",
                    Source = CatalogSearchService.SourceName,
                };
                var apple = ShazamRecognitionService.HttpsOnly(Str(e, "url"));
                if (apple.Length > 0) LinkBuilder.Add(track, "Apple Music", apple);
                var q = $"{artist} {title}";
                foreach (var platform in LinkBuilder.StreamingPlatforms)
                    LinkBuilder.Add(track, platform, LinkBuilder.SearchUrl(platform, q));
                LinkBuilder.Add(track, "YouTube", LinkBuilder.SearchUrl("YouTube", q));
                list.Add(track);
            }
        }
        catch (JsonException) { }
        return list;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";
}
