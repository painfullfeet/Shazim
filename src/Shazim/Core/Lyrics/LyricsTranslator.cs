using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;

namespace Shazim.Core.Lyrics;

/// <summary>Translation and romanization of each lyric line (null where there is none).</summary>
public sealed class LyricsExtras
{
    /// <summary>Language the lyrics are in, as detected ("ja", "ko", "en"…).</summary>
    public string SourceLanguage { get; init; } = "";
    public IReadOnlyList<string?> Translations { get; init; } = Array.Empty<string?>();
    public IReadOnlyList<string?> Romanized { get; init; } = Array.Empty<string?>();

    public bool HasTranslations => Translations.Any(t => !string.IsNullOrWhiteSpace(t));
    public bool HasRomanized => Romanized.Any(t => !string.IsNullOrWhiteSpace(t));
}

/// <summary>
/// Translates lyrics and spells non-Latin scripts in Latin letters (Japanese, Korean, Russian…),
/// with Google Translate's free web endpoint (no key, unofficial). Off by default: turning it on in
/// the settings sends the lyrics text, never anything about the user. Cached on disk per track.
/// </summary>
public sealed class LyricsTranslator
{
    private const string Endpoint = "https://translate.googleapis.com/translate_a/single?client=gtx&dt=t&dt=rm&sl=auto&tl=";
    /// <summary>Longest escaped text sent in one request (keeps the URL well under the limits).</summary>
    private const int MaxEscaped = 5000;

    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<LyricsTranslator> _logger;
    private readonly string _cacheDir;
    private readonly Dictionary<string, LyricsExtras?> _memory = new();

    public LyricsTranslator(IAppHttpClientFactory http, ILogger<LyricsTranslator> logger)
        : this(http, logger, Path.Combine(AppPaths.DataDirectory, "lyrics", "translations")) { }

    public LyricsTranslator(IAppHttpClientFactory http, ILogger<LyricsTranslator> logger, string cacheDir)
    {
        _http = http;
        _logger = logger;
        _cacheDir = cacheDir;
    }

    /// <summary>
    /// Translation into <paramref name="targetLanguage"/> ("fr", "en"…) and romanization of every line,
    /// or null when the service cannot be reached (try again later).
    /// </summary>
    public async Task<LyricsExtras?> GetAsync(string trackId, TrackLyrics lyrics, string targetLanguage, CancellationToken ct = default)
    {
        if (lyrics.IsEmpty) return new LyricsExtras();
        targetLanguage = string.IsNullOrWhiteSpace(targetLanguage) ? "en" : targetLanguage.ToLowerInvariant();
        var key = $"{trackId}|{lyrics.Source}|{lyrics.Lines.Count}|{targetLanguage}";
        lock (_memory) if (_memory.TryGetValue(key, out var known) && known != null) return known;

        var file = Path.Combine(_cacheDir, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key))) + ".json");
        if (Read(file) is { } cached && cached.Translations.Count == lyrics.Lines.Count) return Remember(key, cached);

        var texts = lyrics.Lines.Select(l => l.Text.Trim()).ToList();
        var translations = new string?[texts.Count];
        var romanized = new string?[texts.Count];
        string language = "";
        try
        {
            var client = _http.CreateClient();
            foreach (var chunk in Chunks(texts))
            {
                var joined = string.Join("\n", chunk.Select(i => texts[i]));
                using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + Uri.EscapeDataString(targetLanguage) + "&q=" + Uri.EscapeDataString(joined));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                var parsed = Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                if (parsed == null) return null;
                if (language.Length == 0) language = parsed.Value.Language;
                var tr = SplitLines(parsed.Value.Translation, chunk.Count);
                var ro = SplitLines(parsed.Value.Romanized, chunk.Count);
                for (int k = 0; k < chunk.Count; k++)
                {
                    int i = chunk[k];
                    if (tr != null && !Same(tr[k], texts[i])) translations[i] = tr[k];
                    if (ro != null && !Same(ro[k], texts[i])) romanized[i] = ro[k];
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogInformation("Lyrics translation unavailable: {Message}", ex.Message);
            return null;
        }

        // Already in the wanted language: no translation to show.
        if (string.Equals(language, targetLanguage, StringComparison.OrdinalIgnoreCase)) Array.Clear(translations);
        var extras = new LyricsExtras { SourceLanguage = language, Translations = translations, Romanized = romanized };
        Write(file, extras);
        return Remember(key, extras);
    }

    /// <summary>Indexes of non-empty lines, grouped so each request stays short.</summary>
    private static IEnumerable<List<int>> Chunks(List<string> texts)
    {
        var chunk = new List<int>();
        int size = 0;
        for (int i = 0; i < texts.Count; i++)
        {
            if (texts[i].Length == 0 || texts[i] == "♪") continue;
            int len = Uri.EscapeDataString(texts[i]).Length + 3;
            if (chunk.Count > 0 && size + len > MaxEscaped) { yield return chunk; chunk = new(); size = 0; }
            chunk.Add(i);
            size += len;
        }
        if (chunk.Count > 0) yield return chunk;
    }

    private static bool Same(string? a, string b) =>
        string.IsNullOrWhiteSpace(a) || string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);

    /// <summary>One piece per line, or null when the service merged or split lines (can't be matched).</summary>
    private static string?[]? SplitLines(string text, int count)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Replace("\r", "").Split('\n');
        if (parts.Length == count + 1 && parts[^1].Trim().Length == 0) parts = parts[..^1];
        return parts.Length == count ? parts.Select(p => (string?)p.Trim()).ToArray() : null;
    }

    /// <summary>
    /// Reads Google's answer: [[["translated","original",…]…,[null,null,"target latin","source latin"]],null,"ja",…].
    /// Public for tests.
    /// </summary>
    public static (string Translation, string Romanized, string Language)? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 || root[0].ValueKind != JsonValueKind.Array) return null;
        var translation = new System.Text.StringBuilder();
        var romanized = new System.Text.StringBuilder();
        foreach (var part in root[0].EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Array || part.GetArrayLength() == 0) continue;
            if (part[0].ValueKind == JsonValueKind.String) translation.Append(part[0].GetString());
            else if (part.GetArrayLength() >= 4 && part[3].ValueKind == JsonValueKind.String) romanized.Append(part[3].GetString());
        }
        var language = root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String ? root[2].GetString() ?? "" : "";
        return (translation.ToString(), romanized.ToString(), language);
    }

    private LyricsExtras Remember(string key, LyricsExtras extras)
    {
        lock (_memory) _memory[key] = extras;
        return extras;
    }

    private sealed class Stored
    {
        public string Language { get; set; } = "";
        public List<string?> Translations { get; set; } = new();
        public List<string?> Romanized { get; set; } = new();
    }

    private static LyricsExtras? Read(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var s = JsonSerializer.Deserialize<Stored>(File.ReadAllText(file));
            return s == null ? null : new LyricsExtras { SourceLanguage = s.Language, Translations = s.Translations, Romanized = s.Romanized };
        }
        catch (Exception) { return null; }
    }

    private void Write(string file, LyricsExtras e)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            // Two parts of the app may look up the same song at once: a name of its own for each write.
            var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Stored { Language = e.SourceLanguage, Translations = e.Translations.ToList(), Romanized = e.Romanized.ToList() }));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Lyrics translation cache not written: {Message}", ex.Message);
        }
    }
}
