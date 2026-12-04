using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Video;

/// <summary>A YouTube video that may be the track.</summary>
public sealed class VideoCandidate
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Channel { get; set; } = "";
    public string ThumbnailUrl { get; set; } = "";
}

/// <summary>Videos found for a track, best first, and the one the user picked (if any).</summary>
public sealed class VideoLookup
{
    public List<VideoCandidate> Candidates { get; set; } = new();
    public string? ChosenId { get; set; }
    public DateTime FetchedUtc { get; set; }

    /// <summary>Order in which to try the videos: the user's choice first.</summary>
    public IEnumerable<VideoCandidate> PlayOrder =>
        Candidates.Where(c => c.Id == ChosenId).Concat(Candidates.Where(c => c.Id != ChosenId));
}

public enum YouTubeProblem { None, NoKey, BadKey, Quota, Offline }

/// <summary>Why no video could be looked up (the UI explains it).</summary>
public sealed class YouTubeLookupException : Exception
{
    public YouTubeProblem Problem { get; }
    public YouTubeLookupException(YouTubeProblem problem, string message) : base(message) => Problem = problem;
}

/// <summary>
/// Finds the official YouTube video of a track with the YouTube Data API (the user's own free key),
/// so the official embedded player can play the whole song. One search per track: results are
/// cached on disk (a search costs 100 of the 10,000 daily quota units). Only artist and title are sent.
/// </summary>
public sealed class YouTubeVideoService
{
    private static readonly Regex VideoId = new("^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);
    private static readonly TimeSpan CacheLife = TimeSpan.FromDays(60);
    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<YouTubeVideoService> _logger;
    private readonly Func<string?> _apiKey;
    private readonly string _cacheDir;
    private readonly Dictionary<string, VideoLookup> _memory = new();

    public YouTubeVideoService(IAppHttpClientFactory http, ILogger<YouTubeVideoService> logger, Func<string?> apiKey)
        : this(http, logger, apiKey, Path.Combine(AppPaths.DataDirectory, "videos")) { }

    public YouTubeVideoService(IAppHttpClientFactory http, ILogger<YouTubeVideoService> logger, Func<string?> apiKey, string cacheDir)
    {
        _http = http;
        _logger = logger;
        _apiKey = apiKey;
        _cacheDir = cacheDir;
    }

    public bool HasKey => IsPlausibleKey(_apiKey());

    /// <summary>Google API keys are 39 characters, starting with "AIza".</summary>
    public static bool IsPlausibleKey(string? key) =>
        key != null && Regex.IsMatch(key.Trim(), "^AIza[0-9A-Za-z_-]{35}$");

    public static bool IsVideoId(string? id) => id != null && VideoId.IsMatch(id);

    /// <summary>Videos for the track (from the cache when possible). Throws <see cref="YouTubeLookupException"/>.</summary>
    public async Task<VideoLookup> FindAsync(Track track, CancellationToken ct = default)
    {
        lock (_memory) if (_memory.TryGetValue(track.Id, out var known)) return known;
        var file = CacheFile(track.Id);
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<VideoLookup>(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false)) is { } cached &&
                cached.Candidates.Count > 0 && DateTime.UtcNow - cached.FetchedUtc < CacheLife)
            {
                cached.Candidates.RemoveAll(c => !IsVideoId(c.Id));
                return Remember(track.Id, cached);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }

        var key = _apiKey()?.Trim();
        if (!IsPlausibleKey(key)) throw new YouTubeLookupException(YouTubeProblem.NoKey, "No YouTube API key");

        var lookup = new VideoLookup { Candidates = await SearchAsync(track, key!, ct).ConfigureAwait(false), FetchedUtc = DateTime.UtcNow };
        if (lookup.Candidates.Count > 0) Save(track.Id, lookup);
        return Remember(track.Id, lookup);
    }

    /// <summary>Remembers the video the user picked for this track ("not the right video?").</summary>
    public void Choose(Track track, string videoId)
    {
        if (!IsVideoId(videoId)) return;
        VideoLookup? lookup;
        lock (_memory) _memory.TryGetValue(track.Id, out lookup);
        if (lookup == null) return;
        lookup.ChosenId = videoId;
        Save(track.Id, lookup);
    }

    private VideoLookup Remember(string id, VideoLookup l)
    {
        lock (_memory) _memory[id] = l;
        return l;
    }

    private string CacheFile(string trackId) =>
        Path.Combine(_cacheDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trackId)))[..24] + ".json");

    private void Save(string trackId, VideoLookup lookup)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            File.WriteAllText(CacheFile(trackId), JsonSerializer.Serialize(lookup));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task<List<VideoCandidate>> SearchAsync(Track track, string key, CancellationToken ct)
    {
        var q = Uri.EscapeDataString($"{track.Artist} {track.Title}");
        var url = "https://www.googleapis.com/youtube/v3/search?part=snippet&type=video&videoEmbeddable=true&maxResults=8" +
                  $"&q={q}&key={Uri.EscapeDataString(key)}";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var r = await _http.CreateClient().GetAsync(url, timeout.Token).ConfigureAwait(false);
            var text = await r.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!r.IsSuccessStatusCode)
            {
                var problem = ProblemOf(r.StatusCode, text);
                _logger.LogInformation("YouTube search refused: {Status} {Problem}", (int)r.StatusCode, problem.ToString());
                throw new YouTubeLookupException(problem, "YouTube search refused");
            }
            return Rank(Parse(text), track.Artist, track.Title);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new YouTubeLookupException(YouTubeProblem.Offline, ex.Message);
        }
    }

    internal static YouTubeProblem ProblemOf(HttpStatusCode status, string body)
    {
        if (body.Contains("quotaExceeded", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("rateLimitExceeded", StringComparison.OrdinalIgnoreCase)) return YouTubeProblem.Quota;
        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) return YouTubeProblem.BadKey;
        return YouTubeProblem.Offline;
    }

    /// <summary>Reads a search answer. Untrusted: ids are checked, texts are decoded HTML.</summary>
    public static List<VideoCandidate> Parse(string json)
    {
        var list = new List<VideoCandidate>();
        if (string.IsNullOrWhiteSpace(json) || json.Length > 2_000_000) return list;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idObj) || idObj.ValueKind != JsonValueKind.Object ||
                !idObj.TryGetProperty("videoId", out var idEl) || idEl.GetString() is not { } id || !IsVideoId(id)) continue;
            item.TryGetProperty("snippet", out var sn);
            string S(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? WebUtility.HtmlDecode(v.GetString() ?? "") : "";
            string thumb = "";
            if (sn.ValueKind == JsonValueKind.Object && sn.TryGetProperty("thumbnails", out var th) && th.ValueKind == JsonValueKind.Object)
                foreach (var size in new[] { "medium", "high", "default" })
                    if (th.TryGetProperty(size, out var t) && S(t, "url") is { Length: > 0 } u && u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { thumb = u; break; }
            list.Add(new VideoCandidate { Id = id, Title = S(sn, "title"), Channel = S(sn, "channelTitle"), ThumbnailUrl = thumb });
        }
        return list;
    }

    /// <summary>Puts the official version first: right title and artist, artist's channel or "- Topic", no cover/live/karaoke.</summary>
    public static List<VideoCandidate> Rank(List<VideoCandidate> videos, string artist, string title)
    {
        string a = Fold(Services.TrackExtrasService.MainArtist(artist)), t = Fold(Services.TrackExtrasService.CleanTitle(title));
        int Score(VideoCandidate v, int index)
        {
            string vt = Fold(v.Title), ch = Fold(v.Channel);
            int s = -index; // keep YouTube's order as a tie-breaker
            if (t.Length > 0 && vt.Contains(t)) s += 40;
            if (a.Length > 0 && (vt.Contains(a) || ch.Contains(a))) s += 25;
            if (a.Length > 0 && ch.StartsWith(a)) s += 15;
            if (v.Channel.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase) || ch.EndsWith("vevo")) s += 15;
            if (vt.Contains("official") || vt.Contains("officiel") || vt.Contains("clipofficiel")) s += 8;
            foreach (var bad in new[] { "cover", "karaoke", "live", "reaction", "remix", "8d", "slowed", "sped", "nightcore", "instrumental", "tutorial", "lesson" })
                if (vt.Contains(bad) && !t.Contains(bad)) s -= 30;
            return s;
        }
        return videos.Select((v, i) => (v, s: Score(v, i))).OrderByDescending(x => x.s).Select(x => x.v).ToList();
    }

    private static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder();
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }
}
