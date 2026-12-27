using System.Globalization;
using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;
using Shazim.Core.Recognition;
using Shazim.Core.Services;

namespace Shazim.Core.Catalog;

/// <summary>An artist of Deezer's public catalogue.</summary>
public sealed record CatalogArtist(long Id, string Name, string PictureUrl, int Fans, string Link);

/// <summary>A playlist made by Deezer's editors.</summary>
public sealed record CatalogPlaylist(long Id, string Title, string PictureUrl, int Count);

/// <summary>An album, single or EP of Deezer's public catalogue.</summary>
public sealed record CatalogAlbum(long Id, string Title, string Artist, string CoverUrl, string ReleaseDate, string Kind, string Link)
{
    public DateTime? Released =>
        DateTime.TryParseExact(ReleaseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public string Year => ReleaseDate.Length >= 4 && ReleaseDate[..4].All(char.IsDigit) ? ReleaseDate[..4] : "";
}

/// <summary>
/// Artists, their top songs, albums and similar artists from Deezer's public API (free, no key, no
/// account). Only artist names and Deezer ids are sent. Answers are kept in memory for an hour.
/// Network errors are thrown (<see cref="HttpRequestException"/>, <see cref="TaskCanceledException"/>).
/// </summary>
public sealed class DeezerCatalogService
{
    private const string Api = "https://api.deezer.com/";
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(1);

    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<DeezerCatalogService> _logger;
    private readonly Dictionary<string, (DateTime At, string Body)> _cache = new();

    public DeezerCatalogService(IAppHttpClientFactory http, ILogger<DeezerCatalogService> logger)
    {
        _http = http;
        _logger = logger;
    }

    /// <summary>The artist with this name (or close: accents and case ignored), or null.</summary>
    public async Task<CatalogArtist?> FindArtistAsync(string name, CancellationToken ct = default)
    {
        name = TrackExtrasService.MainArtist(name ?? "");
        if (name.Length == 0) return null;
        if (name.Length > 100) name = name[..100];
        var json = await GetAsync("search/artist?limit=5&q=" + Uri.EscapeDataString(name), ct).ConfigureAwait(false);
        var artists = ParseArtists(json);
        var wanted = Fold(name);
        return artists.FirstOrDefault(a => Fold(a.Name) == wanted);
    }

    /// <summary>Songs of the whole catalogue, small artists included.</summary>
    public async Task<List<Track>> SearchTracksAsync(string query, CancellationToken ct = default) =>
        ParseTracks(await GetAsync("search?limit=40&q=" + Uri.EscapeDataString(query.Length > 100 ? query[..100] : query), ct).ConfigureAwait(false));

    /// <summary>The playlists people listen to the most now.</summary>
    public async Task<List<CatalogPlaylist>> PopularPlaylistsAsync(CancellationToken ct = default)
    {
        using var doc = Parse(await GetAsync("chart/0/playlists?limit=20", ct).ConfigureAwait(false));
        return Data(doc).Where(e => e.ValueKind == JsonValueKind.Object && Long(e, "id") != null && Str(e, "title").Length > 0)
            .Select(e => new CatalogPlaylist(Long(e, "id")!.Value, Str(e, "title"), Https(Str(e, "picture_big")), (int)(Long(e, "nb_tracks") ?? 0))).ToList();
    }

    public async Task<List<Track>> PlaylistTracksAsync(long id, CancellationToken ct = default) =>
        ParseTracks(await GetAsync($"playlist/{id}/tracks?limit=100", ct).ConfigureAwait(false));

    /// <summary>Artists by name, the exact name first, then the most followed.</summary>
    public async Task<List<CatalogArtist>> SearchArtistsAsync(string query, int limit = 6, CancellationToken ct = default)
    {
        if (query.Length > 100) query = query[..100];
        var wanted = Fold(query);
        if (wanted.Length == 0) return new();
        var found = ParseArtists(await GetAsync("search/artist?limit=25&q=" + Uri.EscapeDataString(query), ct).ConfigureAwait(false));
        // Homonyms and tribute bands: only names that share the words typed, one per name.
        return found.Where(a => Fold(a.Name) is { Length: > 0 } n && (n.Contains(wanted) || wanted.Contains(n)))
            .OrderByDescending(a => Fold(a.Name) == wanted).ThenByDescending(a => a.Fans)
            .GroupBy(a => Fold(a.Name)).Select(g => g.First()).Take(limit).ToList();
    }

    public async Task<CatalogArtist?> GetArtistAsync(long id, CancellationToken ct = default)
    {
        var json = await GetAsync($"artist/{id}", ct).ConfigureAwait(false);
        using var doc = Parse(json);
        return doc == null ? null : ReadArtist(doc.RootElement);
    }

    /// <summary>The artist's most played songs on Deezer.</summary>
    public async Task<List<Track>> TopTracksAsync(long artistId, int limit = 10, CancellationToken ct = default) =>
        ParseTracks(await GetAsync($"artist/{artistId}/top?limit={Math.Clamp(limit, 1, 50)}", ct).ConfigureAwait(false));

    /// <summary>Albums, singles and EPs, newest first, one per title.</summary>
    public async Task<List<CatalogAlbum>> AlbumsAsync(long artistId, int limit = 50, CancellationToken ct = default)
    {
        var albums = ParseAlbums(await GetAsync($"artist/{artistId}/albums?limit={Math.Clamp(limit, 1, 100)}", ct).ConfigureAwait(false));
        return albums.OrderByDescending(a => a.ReleaseDate, StringComparer.Ordinal)
                     .GroupBy(a => Fold(a.Title)).Select(g => g.First()).ToList();
    }

    /// <summary>The songs of an album, in order, with the album's cover.</summary>
    public async Task<List<Track>> AlbumTracksAsync(CatalogAlbum album, CancellationToken ct = default)
    {
        var tracks = ParseTracks(await GetAsync($"album/{album.Id}/tracks?limit=100", ct).ConfigureAwait(false));
        foreach (var t in tracks)
        {
            if (t.Album.Length == 0) t.Album = album.Title;
            if (t.AlbumArtUrl.Length == 0) t.AlbumArtUrl = album.CoverUrl;
            if (t.ReleaseYear.Length == 0) t.ReleaseYear = album.Year;
        }
        return tracks;
    }

    /// <summary>Artists that the listeners of this one also play.</summary>
    public async Task<List<CatalogArtist>> RelatedAsync(long artistId, int limit = 12, CancellationToken ct = default) =>
        ParseArtists(await GetAsync($"artist/{artistId}/related?limit={Math.Clamp(limit, 1, 50)}", ct).ConfigureAwait(false));

    private async Task<string> GetAsync(string path, CancellationToken ct)
    {
        lock (_cache)
            if (_cache.TryGetValue(path, out var hit) && DateTime.UtcNow - hit.At < KeepFor) return hit.Body;

        using var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
        request.Headers.TryAddWithoutValidation("User-Agent", "Shazim (https://github.com/painfullfeet/Shazim)");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var r = await _http.CreateClient().SendAsync(request, timeout.Token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        var body = await r.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (body.Length > 3_000_000) throw new HttpRequestException("Answer too large");
        lock (_cache)
        {
            if (_cache.Count > 300) _cache.Clear();
            _cache[path] = (DateTime.UtcNow, body);
        }
        _logger.LogDebug("Deezer catalogue: {Path}", path.Split('?')[0]);
        return body;
    }

    // ===== Parsing (untrusted answers: https links only) =====

    private static JsonDocument? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.TryGetProperty("error", out _)) { doc.Dispose(); return null; }
            return doc;
        }
        catch (JsonException) { return null; }
    }

    private static IEnumerable<JsonElement> Data(JsonDocument? doc) =>
        doc != null && doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            ? data.EnumerateArray() : Enumerable.Empty<JsonElement>();

    internal static List<CatalogArtist> ParseArtists(string json)
    {
        using var doc = Parse(json);
        return Data(doc).Select(ReadArtist).Where(a => a != null).Select(a => a!).ToList();
    }

    private static CatalogArtist? ReadArtist(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || Long(e, "id") is not { } id || Str(e, "name") is not { Length: > 0 } name) return null;
        var picture = Https(Str(e, "picture_xl"));
        if (picture.Length == 0) picture = Https(Str(e, "picture_big"));
        if (picture.Contains("/artist//", StringComparison.Ordinal)) picture = ""; // Deezer's grey placeholder
        return new CatalogArtist(id, name, picture, (int)(Long(e, "nb_fan") ?? 0), Https(Str(e, "link")));
    }

    internal static List<CatalogAlbum> ParseAlbums(string json)
    {
        using var doc = Parse(json);
        var list = new List<CatalogAlbum>();
        foreach (var e in Data(doc))
        {
            if (e.ValueKind != JsonValueKind.Object || Long(e, "id") is not { } id || Str(e, "title") is not { Length: > 0 } title) continue;
            var artist = e.TryGetProperty("artist", out var a) && a.ValueKind == JsonValueKind.Object ? Str(a, "name") : "";
            var cover = Https(Str(e, "cover_xl"));
            if (cover.Length == 0) cover = Https(Str(e, "cover_big"));
            var date = Str(e, "release_date");
            if (date.StartsWith("0000", StringComparison.Ordinal)) date = "";
            list.Add(new CatalogAlbum(id, title, artist, cover, date, Str(e, "record_type"), Https(Str(e, "link"))));
        }
        return list;
    }

    internal static List<Track> ParseTracks(string json)
    {
        using var doc = Parse(json);
        var list = new List<Track>();
        var seen = new HashSet<string>();
        foreach (var e in Data(doc))
        {
            if (e.ValueKind != JsonValueKind.Object || Long(e, "id") is not { } id) continue;
            if (e.TryGetProperty("readable", out var readable) && readable.ValueKind == JsonValueKind.False) continue;
            var title = Str(e, "title");
            var artist = e.TryGetProperty("artist", out var a) && a.ValueKind == JsonValueKind.Object ? Str(a, "name") : "";
            if (title.Length == 0 || artist.Length == 0 || !seen.Add(Fold(artist) + "\u0001" + Fold(title))) continue;
            string album = "", art = "";
            if (e.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.Object)
            {
                album = Str(al, "title");
                art = Https(Str(al, "cover_xl"));
                if (art.Length == 0) art = Https(Str(al, "cover_big"));
            }
            var track = new Track
            {
                Id = "deezer:" + id.ToString(CultureInfo.InvariantCulture),
                Title = title,
                Artist = artist,
                Album = album,
                AlbumArtUrl = art,
                PreviewUrl = Https(Str(e, "preview")),
                DurationMs = (Long(e, "duration") ?? 0) * 1000,
                Source = CatalogSearchService.SourceName, // "from the catalogue": listed under Liked once liked
            };
            var link = Https(Str(e, "link"));
            if (link.Length > 0) LinkBuilder.Add(track, "Deezer", link);
            var q = $"{artist} {title}";
            foreach (var platform in LinkBuilder.StreamingPlatforms)
                LinkBuilder.Add(track, platform, LinkBuilder.SearchUrl(platform, q));
            LinkBuilder.Add(track, "YouTube", LinkBuilder.SearchUrl("YouTube", q));
            list.Add(track);
        }
        return list;
    }

    private static string Https(string url) => ShazamRecognitionService.HttpsOnly(url);

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    /// <summary>Lower case, no accents, letters and digits only: "Beyoncé" and "BEYONCE" match.</summary>
    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var c in s.Normalize(System.Text.NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }
}
