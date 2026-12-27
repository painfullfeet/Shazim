using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Lyrics;

/// <summary>One word of a line, with its own timing (word-by-word lyrics).</summary>
public sealed record LyricWord(TimeSpan Start, TimeSpan Duration, string Text);

public sealed record LyricLine(TimeSpan Time, string Text, IReadOnlyList<LyricWord>? Words = null)
{
    /// <summary>End of the line when words are timed, else null.</summary>
    public TimeSpan? End => Words is { Count: > 0 } w ? w[^1].Start + w[^1].Duration : null;
}

/// <summary>
/// NetEase's word-by-word format ("yrc"): "[lineStart,lineDur](wordStart,wordDur,0)word …" in
/// milliseconds; JSON lines (credits) are skipped.
/// </summary>
public static class YrcParser
{
    private static readonly System.Text.RegularExpressions.Regex LineRx = new(@"^\[(\d+),(\d+)\](.*)$");
    private static readonly System.Text.RegularExpressions.Regex WordRx = new(@"\((\d+),(\d+),\d+\)([^(]*)");

    public static List<LyricLine> Parse(string? yrc)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(yrc)) return lines;
        foreach (var raw in yrc.Replace("\r", "").Split('\n'))
        {
            var m = LineRx.Match(raw.Trim());
            if (!m.Success) continue;
            var words = new List<LyricWord>();
            foreach (System.Text.RegularExpressions.Match w in WordRx.Matches(m.Groups[3].Value))
            {
                if (w.Groups[3].Value.Length == 0) continue;
                words.Add(new LyricWord(TimeSpan.FromMilliseconds(long.Parse(w.Groups[1].Value, CultureInfo.InvariantCulture)),
                    TimeSpan.FromMilliseconds(long.Parse(w.Groups[2].Value, CultureInfo.InvariantCulture)), w.Groups[3].Value));
            }
            if (words.Count == 0) continue;
            var text = string.Concat(words.Select(x => x.Text)).Trim();
            if (text.Length == 0) continue;
            lines.Add(new LyricLine(TimeSpan.FromMilliseconds(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)), text, words));
        }
        lines.Sort((a, b) => a.Time.CompareTo(b.Time));
        return lines;
    }
}

/// <summary>Lyrics of a track: timed lines (karaoke) or plain text.</summary>
public sealed class TrackLyrics
{
    public bool IsSynced { get; init; }
    public bool IsInstrumental { get; init; }
    public IReadOnlyList<LyricLine> Lines { get; init; } = Array.Empty<LyricLine>();

    /// <summary>Length of the track according to the lyrics source (0 if unknown).</summary>
    public double DurationSeconds { get; init; }

    public bool IsEmpty => Lines.Count == 0;

    /// <summary>Where the lyrics come from ("LRCLIB", "NetEase", "lyrics.ovh").</summary>
    public string Source { get; init; } = "LRCLIB";

    /// <summary>Index of the line being sung at <paramref name="position"/>, -1 before the first one.</summary>
    public int IndexAt(TimeSpan position)
    {
        if (!IsSynced || Lines.Count == 0 || position < Lines[0].Time) return -1;
        int lo = 0, hi = Lines.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Lines[mid].Time <= position) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>True when each word has its own timing (karaoke word by word).</summary>
    public bool HasWords => Lines.Any(l => l.Words is { Count: > 0 });

    public static TrackLyrics FromLrc(string? synced, string? plain, bool instrumental = false, double duration = 0, string source = "LRCLIB", string? words = null)
    {
        var timed = YrcParser.Parse(words);
        if (timed.Count > 0) return new TrackLyrics { IsSynced = true, Lines = timed, IsInstrumental = instrumental, DurationSeconds = duration, Source = source };
        var lines = LrcParser.Parse(synced);
        if (lines.Count > 0) return new TrackLyrics { IsSynced = true, Lines = lines, IsInstrumental = instrumental, DurationSeconds = duration, Source = source };
        var text = (plain ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).ToList();
        while (text.Count > 0 && text[0].Length == 0) text.RemoveAt(0);
        while (text.Count > 0 && text[^1].Length == 0) text.RemoveAt(text.Count - 1);
        return new TrackLyrics
        {
            IsSynced = false, IsInstrumental = instrumental, DurationSeconds = duration, Source = source,
            Lines = text.Select(t => new LyricLine(TimeSpan.Zero, t)).ToList()
        };
    }
}

/// <summary>Reads LRC files: "[mm:ss.xx]text", several stamps per line, "[offset:+ms]".</summary>
public static class LrcParser
{
    private static readonly Regex Stamp = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.CultureInvariant);
    private static readonly Regex Offset = new(@"^\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static List<LyricLine> Parse(string? lrc)
    {
        var result = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(lrc)) return result;
        double offsetMs = 0;
        foreach (var raw in lrc.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            var off = Offset.Match(line);
            if (off.Success) { offsetMs = double.Parse(off.Groups[1].Value, CultureInfo.InvariantCulture); continue; }

            var stamps = new List<TimeSpan>();
            int pos = 0;
            Match m;
            while ((m = Stamp.Match(line, pos)).Success && m.Index == pos)
            {
                int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                double frac = 0;
                if (m.Groups[3].Success)
                {
                    var f = m.Groups[3].Value;
                    frac = int.Parse(f, CultureInfo.InvariantCulture) / Math.Pow(10, f.Length);
                }
                stamps.Add(TimeSpan.FromSeconds(min * 60 + sec + frac));
                pos = m.Index + m.Length;
            }
            if (stamps.Count == 0) continue; // metadata ([ar:], [ti:]) or junk
            var text = line[pos..].Trim();
            // Word-level stamps ("<00:12.34>") of the enhanced format are dropped.
            text = Regex.Replace(text, @"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>", "").Trim();
            foreach (var t in stamps)
            {
                // A positive offset makes the lyrics come sooner.
                var time = t - TimeSpan.FromMilliseconds(offsetMs);
                result.Add(new LyricLine(time < TimeSpan.Zero ? TimeSpan.Zero : time, text));
            }
        }
        result.Sort((a, b) => a.Time.CompareTo(b.Time));
        return result;
    }
}

/// <summary>
/// Synced lyrics from LRCLIB (lrclib.net, free, no key), cached on disk in the data folder.
/// Only the artist, title, album and duration of identified tracks are sent.
/// </summary>
public sealed class LyricsService
{
    private const string Api = "https://lrclib.net/api/";
    private const string UserAgent = "Shazim (https://github.com/painfullfeet/Shazim)";
    private static readonly TimeSpan RetryMissingAfter = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<LyricsService> _logger;
    private readonly string _cacheDir;
    private readonly Dictionary<string, TrackLyrics?> _memory = new();
    private readonly SemaphoreSlim _gate = new(2, 2);

    public LyricsService(IAppHttpClientFactory http, ILogger<LyricsService> logger)
        : this(http, logger, Path.Combine(AppPaths.DataDirectory, "lyrics")) { }

    public LyricsService(IAppHttpClientFactory http, ILogger<LyricsService> logger, string cacheDir, Func<string>? provider = null, Func<bool>? wordByWord = null,
        Func<Track, CancellationToken, Task<double>>? songSeconds = null)
    {
        _http = http;
        _logger = logger;
        _cacheDir = cacheDir;
        _provider = provider ?? (() => Providers.Auto);
        _wordByWord = wordByWord ?? (() => false);
        _songSeconds = songSeconds;
    }

    /// <summary>Asks how long the song is when its track does not say: the length is what tells its versions apart.</summary>
    private readonly Func<Track, CancellationToken, Task<double>>? _songSeconds;

    /// <summary>Lyrics timed for a version more than this many seconds longer or shorter are out of step.</summary>
    public const double SameVersion = 4;

    private readonly Func<string> _provider;
    /// <summary>Look for word-by-word timings first (NetEase), the real karaoke.</summary>
    private readonly Func<bool> _wordByWord;

    /// <summary>Lyrics sources the user can pick (settings).</summary>
    public static class Providers
    {
        /// <summary>LRCLIB, then lyrics.ovh (both free and open).</summary>
        public const string Auto = "auto";
        public const string Lrclib = "lrclib";
        /// <summary>Third-party (NetEase Cloud Music, unofficial): many synced lyrics, then LRCLIB.</summary>
        public const string NetEase = "netease";
        /// <summary>Auto plus NetEase when LRCLIB has no synced lyrics.</summary>
        public const string Best = "best";
        public static readonly string[] All = { Auto, Best, Lrclib, NetEase };
    }

    /// <summary>Lyrics of the track, or null when no source has any (or none is reachable).</summary>
    public async Task<TrackLyrics?> GetAsync(Track track, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist)) return null;
        var provider = _provider();
        if (Array.IndexOf(Providers.All, provider) < 0) provider = Providers.Auto;
        bool words = _wordByWord() && provider != Providers.Lrclib;
        // "v2": before, lyrics of another version of the song could be kept.
        var key = (provider == Providers.Auto ? track.Id : track.Id + "|" + provider) + (words ? "|w" : "") + "|v2";
        if (_songSeconds != null)
        {
            var seconds = await _songSeconds(track, ct).ConfigureAwait(false);
            if (Math.Abs(seconds * 1000 - track.DurationMs) > 500) { track = track.Clone(); track.DurationMs = (long)(seconds * 1000); key += "|" + (int)seconds; }
        }
        // Lyrics the user picked with "Wrong lyrics?" win over the usual order.
        if (ReadChoice(track) is { } chosen) return chosen;
        lock (_memory) if (_memory.TryGetValue(key, out var known)) return known;

        var cacheFile = Path.Combine(_cacheDir, CacheName(key));
        var cached = ReadCache(cacheFile);
        if (cached != null && (!cached.NotFound || DateTime.UtcNow - cached.FetchedAt < RetryMissingAfter))
            return Remember(key, cached.ToLyrics());

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entry = words ? await FetchNetEaseAsync(track, ct).ConfigureAwait(false) : null;
            if (entry is not { Words: { Length: > 0 } }) entry = await FetchAllAsync(track, provider, ct).ConfigureAwait(false);
            if (entry == null) return null; // network trouble: try again next time
            WriteCache(cacheFile, entry);
            return Remember(key, entry.ToLyrics());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Sources tried in turn by "Wrong lyrics?", by the name lyrics carry in <see cref="TrackLyrics.Source"/>.</summary>
    public static readonly string[] Rotation = { "LRCLIB", "NetEase", "lyrics.ovh" };

    /// <summary>
    /// "Wrong lyrics?": asks the other sources, in turn after <paramref name="currentSource"/>, and keeps
    /// the first that has lyrics for this track (remembered for next time). Null when none has other lyrics
    /// or they cannot be reached; the current lyrics then stay.
    /// </summary>
    public async Task<TrackLyrics?> TryAnotherSourceAsync(Track track, string? currentSource, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist)) return null;
        if (track.DurationMs == 0 && _songSeconds != null) { track = track.Clone(); track.DurationMs = (long)(await _songSeconds(track, ct).ConfigureAwait(false) * 1000); }
        int start = Math.Max(0, Array.IndexOf(Rotation, currentSource));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (int k = 1; k < Rotation.Length; k++)
            {
                var source = Rotation[(start + k) % Rotation.Length];
                var entry = source switch
                {
                    "LRCLIB" => await FetchAsync(track, ct).ConfigureAwait(false),
                    "NetEase" => await FetchNetEaseAsync(track, ct).ConfigureAwait(false),
                    _ => await FetchOvhAsync(track, ct).ConfigureAwait(false),
                };
                if (entry is not { NotFound: false } || entry.ToLyrics() is not { IsEmpty: false } lyrics) continue;
                WriteCache(Path.Combine(_cacheDir, CacheName(ChoiceKey(track))), entry);
                lock (_memory) _memory[ChoiceKey(track)] = lyrics;
                return lyrics;
            }
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string ChoiceKey(Track track) => "choice|" + track.Id;

    private TrackLyrics? ReadChoice(Track track)
    {
        var key = ChoiceKey(track);
        lock (_memory) if (_memory.TryGetValue(key, out var known)) return known;
        var entry = ReadCache(Path.Combine(_cacheDir, CacheName(key)));
        var lyrics = entry is { NotFound: false } ? entry.ToLyrics() : null;
        lock (_memory) _memory[key] = lyrics;
        return lyrics;
    }

    private TrackLyrics? Remember(string id, TrackLyrics? lyrics)
    {
        if (lyrics is { IsEmpty: true, IsInstrumental: false }) lyrics = null;
        lock (_memory) _memory[id] = lyrics;
        return lyrics;
    }

    /// <summary>
    /// Asks the sources in the chosen order and keeps the first synced lyrics; plain lyrics are kept
    /// as a fallback. Returns null only when every source was unreachable.
    /// </summary>
    private async Task<CacheEntry?> FetchAllAsync(Track track, string provider, CancellationToken ct)
    {
        var order = provider switch
        {
            Providers.Lrclib => new[] { Providers.Lrclib },
            Providers.NetEase => new[] { Providers.NetEase, Providers.Lrclib, "ovh" },
            Providers.Best => new[] { Providers.Lrclib, Providers.NetEase, "ovh" },
            _ => new[] { Providers.Lrclib, "ovh" },
        };
        CacheEntry? plain = null;
        bool anyAnswer = false;
        foreach (var source in order)
        {
            CacheEntry? e = source switch
            {
                Providers.Lrclib => await FetchAsync(track, ct).ConfigureAwait(false),
                Providers.NetEase => await FetchNetEaseAsync(track, ct).ConfigureAwait(false),
                _ => await FetchOvhAsync(track, ct).ConfigureAwait(false),
            };
            if (e == null) continue;
            anyAnswer = true;
            if (e.NotFound) continue;
            if (!string.IsNullOrWhiteSpace(e.Synced) || e.Instrumental) return e;
            plain ??= e;
        }
        return plain ?? (anyAnswer ? CacheEntry.Missing() : null);
    }

    /// <summary>NetEase Cloud Music's public web API (no key): search, then the LRC. Only artist and title are sent.</summary>
    private async Task<CacheEntry?> FetchNetEaseAsync(Track track, CancellationToken ct)
    {
        try
        {
            var client = _http.CreateClient();
            var q = Uri.EscapeDataString($"{Services.TrackExtrasService.MainArtist(track.Artist)} {Services.TrackExtrasService.CleanTitle(track.Title)}");
            var (code, json) = await GetAsync(client, $"https://music.163.com/api/search/get?s={q}&type=1&limit=8", ct).ConfigureAwait(false);
            if (code != 200) return null;
            var id = PickNetEase(json, track);
            if (id == null) return CacheEntry.Missing();
            var (c2, lrcJson) = await GetAsync(client, $"https://music.163.com/api/song/lyric/v1?id={id}&lv=-1&kv=-1&tv=-1&yv=-1", ct).ConfigureAwait(false);
            if (c2 != 200) return null;
            var lrc = ParseNetEaseLyric(lrcJson);
            var yrc = ParseNetEaseWords(lrcJson);
            if (string.IsNullOrWhiteSpace(lrc) && yrc == null) return CacheEntry.Missing();
            return new CacheEntry { Synced = lrc, Words = yrc, Source = "NetEase" };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogInformation("NetEase lyrics unavailable: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>Best NetEase song id for the track (same title and artist), or null. Public for tests.</summary>
    public static long? PickNetEase(string json, Track track)
    {
        string Fold(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"\(.*?\)|\[.*?\]|feat\..*$|[^\p{L}\p{N}]", "");
        string title = Fold(Services.TrackExtrasService.CleanTitle(track.Title)), artist = Fold(Services.TrackExtrasService.MainArtist(track.Artist));
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array) return null;
        foreach (var s in songs.EnumerateArray())
        {
            if (!s.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number) continue;
            var name = s.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : "";
            bool sameArtist = s.TryGetProperty("artists", out var arts) && arts.ValueKind == JsonValueKind.Array &&
                arts.EnumerateArray().Any(a => a.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String && Fold(an.GetString()) is { Length: > 0 } f &&
                                               (f == artist || f.Contains(artist) || artist.Contains(f)));
            var t = Fold(name);
            double seconds = s.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() / 1000 : 0;
            if (!FitsLength(seconds, track)) continue;
            if (sameArtist && t.Length > 0 && (t == title || t.StartsWith(title) || title.StartsWith(t))) return idEl.GetInt64();
        }
        return null;
    }

    /// <summary>The LRC of a NetEase answer, without the credit lines (作词 / 作曲…) NetEase puts at the top.</summary>
    public static string? ParseNetEaseLyric(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("lrc", out var lrc) || lrc.ValueKind != JsonValueKind.Object ||
            !lrc.TryGetProperty("lyric", out var text) || text.ValueKind != JsonValueKind.String) return null;
        var credit = new Regex(@"^\s*(\[[^\]]*\])+\s*[\p{IsCJKUnifiedIdeographs}\s/]+\s*[:：]");
        var lines = (text.GetString() ?? "").Replace("\r", "").Split('\n').Where(l => !credit.IsMatch(l));
        var result = string.Join("\n", lines).Trim();
        return LrcParser.Parse(result).Count > 0 ? result : null;
    }

    /// <summary>NetEase's word-by-word lyrics ("yrc") when it has them and they really contain lines. Public for tests.</summary>
    public static string? ParseNetEaseWords(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("yrc", out var yrc) || yrc.ValueKind != JsonValueKind.Object ||
            !yrc.TryGetProperty("lyric", out var text) || text.ValueKind != JsonValueKind.String) return null;
        var s = text.GetString();
        return YrcParser.Parse(s).Count >= 3 ? s : null;
    }

    /// <summary>lyrics.ovh (free, no key): plain lyrics only, as a last resort.</summary>
    private async Task<CacheEntry?> FetchOvhAsync(Track track, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.lyrics.ovh/v1/{Uri.EscapeDataString(Services.TrackExtrasService.MainArtist(track.Artist))}/{Uri.EscapeDataString(Services.TrackExtrasService.CleanTitle(track.Title))}";
            var (code, json) = await GetAsync(_http.CreateClient(), url, ct).ConfigureAwait(false);
            if (code == 404) return CacheEntry.Missing();
            if (code != 200) return null;
            using var doc = JsonDocument.Parse(json);
            var lyrics = doc.RootElement.TryGetProperty("lyrics", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
            if (string.IsNullOrWhiteSpace(lyrics)) return CacheEntry.Missing();
            // lyrics.ovh sometimes starts with "Paroles de la chanson … par …": drop that header line.
            var text = Regex.Replace(lyrics.Replace("\r", ""), @"^Paroles de la chanson[^\n]*\n", "");
            return new CacheEntry { Plain = text, Source = "lyrics.ovh" };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogInformation("lyrics.ovh unavailable: {Message}", ex.Message);
            return null;
        }
    }

    private async Task<CacheEntry?> FetchAsync(Track track, CancellationToken ct)
    {
        var client = _http.CreateClient();
        try
        {
            // 1. Exact match (needs the duration).
            if (track.DurationMs > 0)
            {
                var url = Api + "get?" + Query(("artist_name", track.Artist), ("track_name", track.Title),
                    ("album_name", track.Album), ("duration", Math.Round(track.DurationMs / 1000.0).ToString(CultureInfo.InvariantCulture)));
                var (status, body) = await GetAsync(client, url, ct).ConfigureAwait(false);
                if (status == 200 && Parse<LrclibItem>(body) is { } exact && (exact.Instrumental || !string.IsNullOrWhiteSpace(exact.SyncedLyrics))) return CacheEntry.From(exact);
                if (status is not (200 or 404)) return null;
            }

            // 2. Search, keep the best candidate (synced lyrics first, then the closest title).
            var searchUrl = Api + "search?" + Query(("track_name", track.Title), ("artist_name", track.Artist));
            var (code, json) = await GetAsync(client, searchUrl, ct).ConfigureAwait(false);
            if (code != 200) return code == 404 ? CacheEntry.Missing() : null;
            var items = Parse<List<LrclibItem>>(json) ?? new();
            var best = Pick(items, track);
            if (best == null) return CacheEntry.Missing();
            var entry = CacheEntry.From(best);
            // Timed for another version: the words are right, the times are not.
            if (!FitsLength(best.Duration, track) && !string.IsNullOrWhiteSpace(best.SyncedLyrics))
            {
                if (string.IsNullOrWhiteSpace(entry.Plain)) entry.Plain = string.Join("\n", LrcParser.Parse(best.SyncedLyrics).Select(l => l.Text));
                entry.Synced = null;
            }
            return entry;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogInformation("Lyrics unavailable: {Message}", ex.Message);
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Whether something this long is the same version of the song (true when one length is not known).</summary>
    private static bool FitsLength(double seconds, Track track) =>
        seconds <= 0 || track.DurationMs <= 0 || Math.Abs(seconds - track.DurationMs / 1000.0) <= SameVersion;

    /// <summary>Best search result for a track. Public for tests.</summary>
    public static LrclibItem? Pick(IEnumerable<LrclibItem> items, Track track)
    {
        string Fold(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"\(.*?\)|\[.*?\]|feat\..*$|[^\p{L}\p{N}]", "");
        var title = Fold(track.Title);
        var artist = Fold(track.Artist);
        return items
            .Where(i => !string.IsNullOrWhiteSpace(i.SyncedLyrics) || !string.IsNullOrWhiteSpace(i.PlainLyrics) || i.Instrumental)
            .Select(i => (Item: i,
                Score: (Fold(i.TrackName) == title ? 4 : Fold(i.TrackName).Contains(title) || title.Contains(Fold(i.TrackName)) ? 2 : 0)
                     + (Fold(i.ArtistName) == artist ? 3 : Fold(i.ArtistName).Contains(artist) || artist.Contains(Fold(i.ArtistName)) ? 1 : 0)
                     + (!string.IsNullOrWhiteSpace(i.SyncedLyrics) && FitsLength(i.Duration, track) ? 2 : 0)))
            .Where(x => x.Score >= 4)
            .OrderByDescending(x => x.Score)
            // Among equals, the closest length: half a second counts in lyrics.
            .ThenBy(x => track.DurationMs > 0 && x.Item.Duration > 0 ? Math.Abs(x.Item.Duration - track.DurationMs / 1000.0) : 0)
            .Select(x => x.Item)
            .FirstOrDefault();
    }

    private static async Task<(int Status, string Body)> GetAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
    }

    private static string Query(params (string Key, string? Value)[] parts) =>
        string.Join("&", parts.Where(p => !string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value!)));

    private static T? Parse<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static string CacheName(string trackId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(trackId))) + ".json";

    private CacheEntry? ReadCache(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<CacheEntry>(File.ReadAllText(file), Json) : null; }
        catch { return null; }
    }

    private void WriteCache(string file, CacheEntry entry)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            // Two parts of the app may look up the same song at once: a name of its own for each write.
            var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entry));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Lyrics cache not written: {Message}", ex.Message);
        }
    }

    public sealed class LrclibItem
    {
        [JsonPropertyName("trackName")] public string? TrackName { get; set; }
        [JsonPropertyName("artistName")] public string? ArtistName { get; set; }
        [JsonPropertyName("albumName")] public string? AlbumName { get; set; }
        [JsonPropertyName("duration")] public double Duration { get; set; }
        [JsonPropertyName("instrumental")] public bool Instrumental { get; set; }
        [JsonPropertyName("plainLyrics")] public string? PlainLyrics { get; set; }
        [JsonPropertyName("syncedLyrics")] public string? SyncedLyrics { get; set; }
    }

    private sealed class CacheEntry
    {
        public string? Synced { get; set; }
        public string? Plain { get; set; }
        public bool Instrumental { get; set; }
        public double Duration { get; set; }
        public bool NotFound { get; set; }
        public DateTime FetchedAt { get; set; } = DateTime.UtcNow;
        public string? Source { get; set; }
        /// <summary>Word-by-word timings (NetEase "yrc"), when available.</summary>
        public string? Words { get; set; }

        public static CacheEntry From(LrclibItem i) => new()
        {
            Synced = i.SyncedLyrics, Plain = i.PlainLyrics, Instrumental = i.Instrumental, Duration = i.Duration, Source = "LRCLIB"
        };

        public static CacheEntry Missing() => new() { NotFound = true };

        public TrackLyrics? ToLyrics() => NotFound ? null : TrackLyrics.FromLrc(Synced, Plain, Instrumental, Duration, Source ?? "LRCLIB", Words);
    }
}

/// <summary>
/// Where the song is now, from the Shazam match: the sample that started at <see cref="SampleStartUtc"/>
/// was <see cref="OffsetSeconds"/> into the track.
/// </summary>
public readonly record struct PlaybackAnchor(string TrackId, double OffsetSeconds, DateTime SampleStartUtc)
{
    public TimeSpan PositionAt(DateTime utcNow, double nudgeSeconds = 0) =>
        TimeSpan.FromSeconds(Math.Max(0, OffsetSeconds + (utcNow - SampleStartUtc).TotalSeconds + nudgeSeconds));
}
