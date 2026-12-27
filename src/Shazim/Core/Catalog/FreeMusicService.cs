using System.Globalization;
using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Models;
using Shazim.Core.Recognition;

namespace Shazim.Core.Catalog;

/// <summary>
/// Whole songs that their makers let anyone hear: Audius (independent artists) and the netlabels of the Internet
/// Archive (Creative Commons albums). No key. Unlike YouTube's, they may play with the screen off, and those whose
/// makers allow it may be kept on the phone. Such a track carries its sound in <see cref="Track.PreviewUrl"/> and
/// its licence in <see cref="Track.Label"/>.
/// </summary>
public sealed class FreeMusicService(IAppHttpClientFactory http)
{
    public const string Audius = "audius:", Archive = "archive:", Phone = "phone:";
    private const string AudiusApi = "https://api.audius.co/v1/", Downloadable = "audius-download";

    /// <summary>Whether <see cref="Track.PreviewUrl"/> is the whole song.</summary>
    public static bool IsWhole(Track t) => new[] { Audius, Archive, Phone }.Any(p => t.Id.StartsWith(p, StringComparison.Ordinal));
    public static bool CanDownload(Track t) => t.Id.StartsWith(Archive, StringComparison.Ordinal) || t.Id.StartsWith(Audius, StringComparison.Ordinal) && t.Source == Downloadable;

    public async Task<List<Track>> TrendingAsync(CancellationToken ct = default) =>
        ParseAudius(await GetAsync(AudiusApi + "tracks/trending?app_name=Kelzik&limit=60", ct).ConfigureAwait(false));

    public async Task<List<Track>> SearchAsync(string query, CancellationToken ct = default) =>
        ParseAudius(await GetAsync(AudiusApi + "tracks/search?app_name=Kelzik&limit=40&query=" + Uri.EscapeDataString(Short(query)), ct).ConfigureAwait(false));

    /// <summary>Netlabel albums, the most downloaded first; the best known of all when <paramref name="query"/> is empty.</summary>
    public async Task<List<CatalogAlbum>> AlbumsAsync(string query, CancellationToken ct = default)
    {
        // Letters and digits only: the rest has a meaning in the Archive's query language.
        var words = new string(Short(query).Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var q = "collection:netlabels AND mediatype:audio AND licenseurl:*creativecommons*" + string.Concat(words.Select(w => $" AND (title:\"{w}\" OR creator:\"{w}\" OR subject:\"{w}\")"));
        return ParseArchive(await GetAsync("https://archive.org/advancedsearch.php?fl[]=identifier&fl[]=title&fl[]=creator&fl[]=date&rows=30&output=json&sort[]=downloads+desc&q=" + Uri.EscapeDataString(q), ct).ConfigureAwait(false));
    }

    public async Task<List<Track>> AlbumTracksAsync(string albumLink, CancellationToken ct = default) =>
        ParseArchiveFiles(await GetAsync("https://archive.org/metadata/" + Uri.EscapeDataString(albumLink.Split('/')[^1]), ct).ConfigureAwait(false));

    private static string Short(string s) => s.Length > 100 ? s[..100] : s;

    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "Shazim (https://github.com/painfullfeet/Shazim)");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var r = await http.CreateClient().SendAsync(request, timeout.Token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        var body = await r.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        return body.Length > 5_000_000 ? throw new HttpRequestException("Answer too large") : body;
    }

    // ===== Reading the answers (untrusted) =====

    public static List<Track> ParseAudius(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<Track>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in data.EnumerateArray())
        {
            string id = Str(e, "id"), title = Str(e, "title");
            if (id.Length is 0 or > 20 || !id.All(char.IsAsciiLetterOrDigit) || title.Length == 0) continue;
            if (Is(e, "is_stream_gated") || Is(e, "is_delete") || Is(e, "is_unlisted") || e.TryGetProperty("is_streamable", out var s) && s.ValueKind == JsonValueKind.False) continue;
            var user = e.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object ? Str(u, "name") : "";
            var art = e.TryGetProperty("artwork", out var a) && a.ValueKind == JsonValueKind.Object ? Str(a, "480x480") : "";
            list.Add(new Track
            {
                Id = Audius + id, Title = title, Artist = user, Genre = Str(e, "genre"), AlbumArtUrl = ShazamRecognitionService.HttpsOnly(art),
                DurationMs = e.TryGetProperty("duration", out var d) && d.TryGetInt64(out var n) ? n * 1000 : 0,
                PreviewUrl = $"{AudiusApi}tracks/{id}/stream?app_name=Kelzik", Label = "Audius",
                Source = Is(e, "is_downloadable") && !Is(e, "is_download_gated") ? Downloadable : "audius",
            });
        }
        return list;
    }

    public static List<CatalogAlbum> ParseArchive(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<CatalogAlbum>();
        if (!doc.RootElement.TryGetProperty("response", out var r) || !r.TryGetProperty("docs", out var docs) || docs.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in docs.EnumerateArray())
        {
            string id = Str(e, "identifier"), date = Str(e, "date");
            if (id.Length == 0 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))) continue;
            list.Add(new CatalogAlbum(0, Str(e, "title"), Str(e, "creator"), "https://archive.org/services/img/" + id, date.Length >= 10 ? date[..10] : "", "free", "https://archive.org/details/" + id));
        }
        return list;
    }

    public static List<Track> ParseArchiveFiles(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<(int Number, Track Track)>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("metadata", out var m) || !root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return new();
        string id = Str(m, "identifier"), album = Str(m, "title"), creator = Str(m, "creator"), licence = Str(m, "licenseurl");
        if (!licence.Contains("creativecommons.org", StringComparison.OrdinalIgnoreCase)) return new();
        foreach (var f in files.EnumerateArray())
        {
            // The songs exist in several formats: the first MP3 of each.
            string name = Str(f, "name"), title = Str(f, "title");
            if (!name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) continue;
            var original = Str(f, "original");
            var key = Path.GetFileNameWithoutExtension(original.Length > 0 ? original : name).Replace("_vbr", "").Replace("_64kb", "");
            if (list.Any(x => x.Track.Id == $"{Archive}{id}/{key}")) continue;
            int.TryParse(Str(f, "track").Split('/')[0], out int number);
            var by = Str(f, "creator") is { Length: > 0 } c ? c : Str(f, "artist") is { Length: > 0 } a ? a : creator;
            list.Add((number, new Track
            {
                Id = $"{Archive}{id}/{key}", Title = title.Length > 0 ? title : key, Artist = by, Album = album, AlbumArtUrl = "https://archive.org/services/img/" + id,
                DurationMs = (long)(Seconds(Str(f, "length")) * 1000), Source = "archive", Label = Licence(licence),
                PreviewUrl = $"https://archive.org/download/{id}/{string.Join('/', name.Split('/').Select(Uri.EscapeDataString))}",
            }));
        }
        return list.OrderBy(x => x.Number).Select(x => x.Track).ToList();
    }

    /// <summary>"http://creativecommons.org/licenses/by-nc-nd/2.5/" → "CC BY-NC-ND".</summary>
    private static string Licence(string url) => url.Split('/') is { Length: > 4 } p && p[3] == "licenses" ? "CC " + p[4].ToUpperInvariant() : "CC0";

    /// <summary>"245.31" or "4:05".</summary>
    private static double Seconds(string s)
    {
        double total = 0;
        foreach (var part in s.Split(':'))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return 0;
            total = total * 60 + n;
        }
        return total is > 0 and < 86400 ? total : 0;
    }

    private static bool Is(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>A text, or the first of a list of texts (the Archive answers either).</summary>
    private static string Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return "";
        if (v.ValueKind == JsonValueKind.Array) v = v.EnumerateArray().FirstOrDefault();
        return v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
    }
}
