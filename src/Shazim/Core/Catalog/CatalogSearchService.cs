using System.Globalization;
using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;
using Shazim.Core.Recognition;

namespace Shazim.Core.Catalog;

/// <summary>
/// Searches any song in Apple's public iTunes catalogue (free, no key). Only the words typed
/// by the user are sent. Results become <see cref="Track"/>s with Source "search".
/// </summary>
public sealed class CatalogSearchService
{
    public const string SourceName = "search";
    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<CatalogSearchService> _logger;

    public CatalogSearchService(IAppHttpClientFactory http, ILogger<CatalogSearchService> logger)
    {
        _http = http;
        _logger = logger;
    }

    /// <summary>Searches songs. Throws <see cref="HttpRequestException"/> when offline.</summary>
    public async Task<List<Track>> SearchAsync(string query, CancellationToken ct = default)
    {
        query = query.Trim();
        if (query.Length == 0) return new();
        if (query.Length > 120) query = query[..120];

        var url = $"https://itunes.apple.com/search?media=music&entity=song&limit=40&country={Country()}&term={Uri.EscapeDataString(query)}";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var r = await _http.CreateClient().GetAsync(url, timeout.Token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        var text = await r.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        var tracks = Parse(text);
        _logger.LogDebug("Catalogue search: {Count} results", tracks.Count);
        return tracks;
    }

    /// <summary>The user's country, for catalogues that differ by country.</summary>
    public static string Country()
    {
        string country;
        try { country = RegionInfo.CurrentRegion.TwoLetterISORegionName; }
        catch (ArgumentException) { country = "FR"; }
        return country.Length == 2 && country.All(char.IsLetter) ? country : "FR";
    }

    /// <summary>Reads an iTunes Search API answer. Untrusted: only https links are kept.</summary>
    public static List<Track> Parse(string json)
    {
        var list = new List<Track>();
        if (string.IsNullOrWhiteSpace(json) || json.Length > 5_000_000) return list;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return list;

        var seen = new HashSet<string>();
        foreach (var r in results.EnumerateArray())
        {
            if (Str(r, "kind") is { Length: > 0 } kind && kind != "song") continue;
            if (r.ValueKind != JsonValueKind.Object) continue;
            if (!r.TryGetProperty("trackId", out var idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt64(out var id)) continue;
            var title = Str(r, "trackName");
            var artist = Str(r, "artistName");
            if (title.Length == 0 || artist.Length == 0) continue;
            if (!seen.Add(title.ToLowerInvariant() + "\u0001" + artist.ToLowerInvariant())) continue; // same song on several albums

            var art = ShazamRecognitionService.HttpsOnly(Str(r, "artworkUrl100"));
            if (art.Length > 0) art = art.Replace("100x100bb", "600x600bb", StringComparison.Ordinal);
            var release = Str(r, "releaseDate");

            var track = new Track
            {
                Id = "itunes:" + id.ToString(CultureInfo.InvariantCulture),
                Title = title,
                Artist = artist,
                Album = Str(r, "collectionName"),
                AlbumArtUrl = art,
                Genre = Str(r, "primaryGenreName"),
                ReleaseYear = release.Length >= 4 && release[..4].All(char.IsDigit) ? release[..4] : "",
                PreviewUrl = ShazamRecognitionService.HttpsOnly(Str(r, "previewUrl")),
                DurationMs = r.TryGetProperty("trackTimeMillis", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt64(out var ms) && ms > 0 ? ms : 0,
                Source = SourceName,
            };

            var apple = ShazamRecognitionService.HttpsOnly(Str(r, "trackViewUrl"));
            if (apple.Length > 0) LinkBuilder.Add(track, "Apple Music", apple);
            var q = $"{artist} {title}";
            foreach (var platform in LinkBuilder.StreamingPlatforms)
                LinkBuilder.Add(track, platform, LinkBuilder.SearchUrl(platform, q));
            LinkBuilder.Add(track, "YouTube", LinkBuilder.SearchUrl("YouTube", q));
            list.Add(track);
        }
        return list;
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? "").Trim() : "";
}
