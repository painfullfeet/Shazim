using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;

namespace Shazim.Core.Lyrics;

/// <summary>A song that contains the words typed: artist and title (the catalog then finds it to play).</summary>
public sealed record LyricsHit(string Artist, string Title);

/// <summary>
/// "I only know a line of the chorus": finds songs from a phrase of their lyrics. Asks NetEase's
/// lyrics search (no key, unofficial), then LRCLIB's search. Only the typed words are sent.
/// </summary>
public sealed class LyricsFinder
{
    private const string UserAgent = "Shazim (https://github.com/painfullfeet/Shazim)";
    public const int MaxHits = 10;

    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<LyricsFinder> _logger;

    public LyricsFinder(IAppHttpClientFactory http, ILogger<LyricsFinder> logger)
    {
        _http = http;
        _logger = logger;
    }

    /// <summary>Songs whose lyrics contain <paramref name="phrase"/>, best first; null when no source can be reached.</summary>
    public async Task<List<LyricsHit>?> FindAsync(string phrase, CancellationToken ct = default)
    {
        phrase = phrase.Trim();
        if (phrase.Length < 3) return new();
        if (phrase.Length > 150) phrase = phrase[..150];
        var q = Uri.EscapeDataString(phrase);

        var netEase = await GetAsync($"https://music.163.com/api/search/get?s={q}&type=1006&limit=10", ct).ConfigureAwait(false);
        var lrclib = await GetAsync($"https://lrclib.net/api/search?q={q}", ct).ConfigureAwait(false);
        if (netEase == null && lrclib == null) return null;

        var hits = new List<LyricsHit>();
        if (netEase != null) hits.AddRange(ParseNetEase(netEase));
        if (lrclib != null) hits.AddRange(ParseLrclib(lrclib, phrase));
        return hits
            .GroupBy(h => (Fold(h.Artist), Fold(h.Title)))
            .Select(g => g.First())
            .Take(MaxHits)
            .ToList();
    }

    private async Task<string?> GetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await _http.CreateClient().SendAsync(request, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogInformation("Lyrics search unavailable: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>NetEase lyrics search ("type=1006"): result.songs[].name / artists[].name. Public for tests.</summary>
    public static IEnumerable<LyricsHit> ParseNetEase(string json)
    {
        var hits = new List<LyricsHit>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array) return hits;
            foreach (var s in songs.EnumerateArray())
            {
                var title = Str(s, "name");
                string artist = "";
                if (s.TryGetProperty("artists", out var arts) && arts.ValueKind == JsonValueKind.Array)
                    artist = string.Join(", ", arts.EnumerateArray().Select(a => Str(a, "name")).Where(n => n.Length > 0));
                if (title.Length > 0 && artist.Length > 0) hits.Add(new LyricsHit(artist, title));
            }
        }
        catch (JsonException) { }
        return hits;
    }

    /// <summary>LRCLIB search results, keeping those whose lyrics really contain the words first. Public for tests.</summary>
    public static IEnumerable<LyricsHit> ParseLrclib(string json, string phrase)
    {
        var hits = new List<(LyricsHit Hit, bool Contains)>();
        var needle = Fold(phrase);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<LyricsHit>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var title = Str(item, "trackName");
                var artist = Str(item, "artistName");
                if (title.Length == 0 || artist.Length == 0) continue;
                bool contains = needle.Length > 0 && Fold(Str(item, "plainLyrics")).Contains(needle);
                hits.Add((new LyricsHit(artist, title), contains));
            }
        }
        catch (JsonException) { }
        return hits.OrderByDescending(h => h.Contains).Select(h => h.Hit);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() ?? "" : "";

    /// <summary>Lower case, letters and digits only, for comparisons.</summary>
    private static string Fold(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
