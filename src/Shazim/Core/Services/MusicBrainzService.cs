using System.Globalization;
using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Services;

/// <summary>What MusicBrainz knows about a recording: first release, original album, people who made it.</summary>
public sealed class MusicBrainzFacts
{
    /// <summary>First release date, "2000", "2000-11" or "2000-11-13".</summary>
    public string? FirstRelease { get; set; }
    /// <summary>Title of the earliest album or single the recording appeared on.</summary>
    public string? OriginalRelease { get; set; }
    /// <summary>("producer", "Thomas Bangalter"), ("composer", …), ("vocal", …)…</summary>
    public List<KeyValuePair<string, string>> Credits { get; set; } = new();
    public string? RecordingId { get; set; }
    public DateTime FetchedUtc { get; set; } = DateTime.UtcNow;
    public bool NotFound { get; set; }
}

/// <summary>
/// MusicBrainz (open music encyclopedia) and ListenBrainz (open listening data): free, no key.
/// MusicBrainz asks for at most one request per second and a named User-Agent: every call goes
/// through one gate. Answers are cached on disk. Only the ISRC, or artist and title, are sent.
/// </summary>
public sealed class MusicBrainzService
{
    private const string UserAgent = "Shazim/3.0 ( https://github.com/painfullfeet/Shazim )";
    private static readonly TimeSpan RetryMissingAfter = TimeSpan.FromDays(14);
    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<MusicBrainzService> _logger;
    private readonly string _cacheDir;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastCall = DateTime.MinValue;
    private readonly Dictionary<string, MusicBrainzFacts?> _memory = new();
    private readonly Dictionary<string, (DateTime At, List<string> Names)> _similar = new();

    public MusicBrainzService(IAppHttpClientFactory http, ILogger<MusicBrainzService> logger)
        : this(http, logger, Path.Combine(AppPaths.DataDirectory, "musicbrainz")) { }

    public MusicBrainzService(IAppHttpClientFactory http, ILogger<MusicBrainzService> logger, string cacheDir)
    {
        _http = http;
        _logger = logger;
        _cacheDir = cacheDir;
    }

    // ===== Facts for the song page =====

    public async Task<MusicBrainzFacts?> GetFactsAsync(Track track, string? isrc, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist)) return null;
        var key = TrackExtrasService.MainArtist(track.Artist).ToLowerInvariant() + "\u0001" + TrackExtrasService.CleanTitle(track.Title).ToLowerInvariant();
        lock (_memory) if (_memory.TryGetValue(key, out var known)) return known;
        var file = Path.Combine(_cacheDir, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key))) + ".json");
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<MusicBrainzFacts>(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false)) is { } cached &&
                (!cached.NotFound || DateTime.UtcNow - cached.FetchedUtc < RetryMissingAfter))
                return Remember(key, cached);
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }

        try
        {
            var facts = await FetchFactsAsync(track, isrc, ct).ConfigureAwait(false);
            if (facts == null) return null; // offline: try again next time
            try
            {
                Directory.CreateDirectory(_cacheDir);
                await File.WriteAllTextAsync(file, JsonSerializer.Serialize(facts), ct).ConfigureAwait(false);
            }
            catch (IOException) { }
            return Remember(key, facts);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            _logger.LogInformation("MusicBrainz unavailable: {Message}", ex.Message);
            return null;
        }
    }

    private MusicBrainzFacts? Remember(string key, MusicBrainzFacts f)
    {
        var shown = f.NotFound ? null : f;
        lock (_memory) _memory[key] = shown;
        return shown;
    }

    private async Task<MusicBrainzFacts?> FetchFactsAsync(Track track, string? isrc, CancellationToken ct)
    {
        string? recordingId = null;
        string? firstRelease = null;
        if (!string.IsNullOrWhiteSpace(isrc))
        {
            using var doc = await GetJsonAsync($"https://musicbrainz.org/ws/2/isrc/{Uri.EscapeDataString(isrc)}?inc=artist-credits&fmt=json", ct).ConfigureAwait(false);
            if (doc != null) (recordingId, firstRelease) = PickRecording(doc.RootElement, track.Artist);
        }
        if (recordingId == null)
        {
            var q = $"recording:\"{Escape(TrackExtrasService.CleanTitle(track.Title))}\" AND artist:\"{Escape(TrackExtrasService.MainArtist(track.Artist))}\"";
            using var doc = await GetJsonAsync("https://musicbrainz.org/ws/2/recording?limit=10&fmt=json&query=" + Uri.EscapeDataString(q), ct).ConfigureAwait(false);
            if (doc == null) return null;
            (recordingId, firstRelease) = PickRecording(doc.RootElement, track.Artist, minScore: 90);
        }
        if (recordingId == null) return new MusicBrainzFacts { NotFound = true };

        using var rec = await GetJsonAsync($"https://musicbrainz.org/ws/2/recording/{recordingId}?inc=artist-rels+work-rels+work-level-rels+releases&fmt=json", ct).ConfigureAwait(false);
        if (rec == null) return null;
        return ParseRecording(rec.RootElement, recordingId, firstRelease);
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Among the recordings, the one by the same artist with the earliest first release. Public for tests.</summary>
    public static (string? Id, string? FirstRelease) PickRecording(JsonElement root, string artist, int minScore = 0)
    {
        if (!root.TryGetProperty("recordings", out var list) || list.ValueKind != JsonValueKind.Array) return (null, null);
        var main = Fold(TrackExtrasService.MainArtist(artist));
        (string? Id, string? Date) best = (null, null);
        foreach (var r in list.EnumerateArray())
        {
            if (minScore > 0 && r.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number && sc.GetInt32() < minScore) continue;
            bool sameArtist = !r.TryGetProperty("artist-credit", out var credits) || credits.ValueKind != JsonValueKind.Array ||
                credits.EnumerateArray().Any(c => c.TryGetProperty("name", out var n) && Fold(n.GetString()) is { Length: > 0 } f && (f.Contains(main) || main.Contains(f)));
            if (!sameArtist) continue;
            var id = r.TryGetProperty("id", out var i) ? i.GetString() : null;
            var date = r.TryGetProperty("first-release-date", out var d) ? d.GetString() : null;
            if (id == null) continue;
            if (best.Id == null || (!string.IsNullOrEmpty(date) && (string.IsNullOrEmpty(best.Date) || string.CompareOrdinal(date, best.Date) < 0)))
                best = (id, date);
        }
        return best;
    }

    /// <summary>Credits and original release from a recording lookup. Public for tests.</summary>
    public static MusicBrainzFacts ParseRecording(JsonElement r, string recordingId, string? firstRelease)
    {
        var facts = new MusicBrainzFacts { RecordingId = recordingId };
        facts.FirstRelease = (r.TryGetProperty("first-release-date", out var d) ? d.GetString() : null) is { Length: > 0 } fr ? fr : firstRelease;
        if (r.TryGetProperty("releases", out var rels) && rels.ValueKind == JsonValueKind.Array)
            facts.OriginalRelease = rels.EnumerateArray()
                .Select(x => (Title: x.TryGetProperty("title", out var t) ? t.GetString() : null, Date: x.TryGetProperty("date", out var dt) ? dt.GetString() ?? "" : ""))
                .Where(x => !string.IsNullOrEmpty(x.Title) && x.Date.Length > 0)
                .OrderBy(x => x.Date, StringComparer.Ordinal).Select(x => x.Title).FirstOrDefault();
        var seen = new HashSet<string>();
        void Add(string role, string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(role + "|" + name) || facts.Credits.Count >= 12) return;
            facts.Credits.Add(new(role, name));
        }
        if (r.TryGetProperty("relations", out var relations) && relations.ValueKind == JsonValueKind.Array)
            foreach (var rel in relations.EnumerateArray())
            {
                var type = rel.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "";
                if (rel.TryGetProperty("artist", out var a) && a.TryGetProperty("name", out var an) && type is "producer" or "vocal" or "mix" or "remixer" or "instrument")
                    Add(type == "instrument" ? "musician" : type, an.GetString());
                // Songwriters live on the "work" (the song itself).
                if (type == "performance" && rel.TryGetProperty("work", out var w) && w.TryGetProperty("relations", out var wr) && wr.ValueKind == JsonValueKind.Array)
                    foreach (var x in wr.EnumerateArray())
                    {
                        var wt = x.TryGetProperty("type", out var wty) ? wty.GetString() ?? "" : "";
                        if (wt is "composer" or "lyricist" or "writer" && x.TryGetProperty("artist", out var wa) && wa.TryGetProperty("name", out var wan))
                            Add(wt, wan.GetString());
                    }
            }
        return facts;
    }

    // ===== Similar artists (ListenBrainz) =====

    /// <summary>
    /// Artists listeners of <paramref name="artist"/> also play, from ListenBrainz's public listening
    /// data (via the artist's MusicBrainz id). Empty when unknown or offline.
    /// </summary>
    public async Task<List<string>> SimilarArtistsAsync(string artist, CancellationToken ct = default)
    {
        var name = TrackExtrasService.MainArtist(artist);
        var key = name.ToLowerInvariant();
        lock (_similar) if (_similar.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromDays(3)) return hit.Names;
        try
        {
            using var search = await GetJsonAsync("https://musicbrainz.org/ws/2/artist?limit=3&fmt=json&query=" + Uri.EscapeDataString($"artist:\"{Escape(name)}\""), ct).ConfigureAwait(false);
            if (search == null) return new();
            var mbid = PickArtist(search.RootElement, name);
            if (mbid == null) return Keep(key, new());
            var client = _http.CreateClient();
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.listenbrainz.org/1/lb-radio/artist/{mbid}?mode=easy&max_similar_artists=10&max_recordings_per_artist=1&pop_begin=0&pop_end=100");
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var resp = await client.SendAsync(req, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return new();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            return Keep(key, ParseSimilar(doc.RootElement, name));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            _logger.LogInformation("ListenBrainz unavailable: {Message}", ex.Message);
            return new();
        }
    }

    private List<string> Keep(string key, List<string> names)
    {
        lock (_similar) _similar[key] = (DateTime.UtcNow, names);
        return names;
    }

    /// <summary>The MusicBrainz id of the artist with that exact name (best score). Public for tests.</summary>
    public static string? PickArtist(JsonElement root, string name)
    {
        if (!root.TryGetProperty("artists", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var want = Fold(name);
        foreach (var a in list.EnumerateArray())
            if (a.TryGetProperty("name", out var n) && Fold(n.GetString()) == want && a.TryGetProperty("id", out var id)) return id.GetString();
        return null;
    }

    /// <summary>Similar artist names from an lb-radio answer, without the artist itself. Public for tests.</summary>
    public static List<string> ParseSimilar(JsonElement root, string self)
    {
        var me = Fold(self);
        var names = new List<string>();
        if (root.ValueKind != JsonValueKind.Object) return names;
        foreach (var group in root.EnumerateObject())
        {
            if (group.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in group.Value.EnumerateArray())
                if (item.TryGetProperty("similar_artist_name", out var n) && n.GetString() is { Length: > 0 } s && Fold(s) != me &&
                    !names.Contains(s, StringComparer.OrdinalIgnoreCase))
                    names.Add(s);
        }
        return names;
    }

    // ===== Plumbing =====

    private static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var c in s.Normalize(System.Text.NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>One MusicBrainz call at a time, at least 1.1 s apart; one retry on "503 slow down".</summary>
    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var wait = _lastCall + TimeSpan.FromMilliseconds(attempt == 0 ? 1100 : 2500) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
                _lastCall = DateTime.UtcNow;
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                using var resp = await _http.CreateClient().SendAsync(req, timeout.Token).ConfigureAwait(false);
                if ((int)resp.StatusCode == 503) continue;
                if ((int)resp.StatusCode == 404) return JsonDocument.Parse("{}");
                if (!resp.IsSuccessStatusCode) return null;
                return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            }
            return null;
        }
        finally { _gate.Release(); }
    }
}
