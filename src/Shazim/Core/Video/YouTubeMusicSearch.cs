using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shazim.Core.Catalog;
using Shazim.Core.Interfaces;
using Shazim.Core.Models;
using Shazim.Core.Recognition;
using Shazim.Core.Services;

namespace Shazim.Core.Video;

/// <summary>
/// YouTube Music's own search (no key, unofficial): the only free source that tells a song (the album's audio) from
/// its clip, with both lengths. "Bad" is 4:08 as a song and 18:06 as a clip. Only the words searched are sent.
/// Google refuses whoever asks too often: ask only for what is about to play, and wait longer after each refusal.
/// </summary>
public sealed class YouTubeMusicSearch(IAppHttpClientFactory http)
{
    private const string Songs = "EgWKAQIIAWoKEAkQBRAKEAMQBA%3D%3D", Clips = "EgWKAQIQAWoKEAkQChAFEAMQBA%3D%3D";
    private static readonly Regex Length = new(@"^(?:(\d+):)?(\d{1,2}):(\d\d)$", RegexOptions.Compiled);

    private static readonly int[] PauseMinutes = { 2, 10, 60 };
    private DateTime _pausedUntil;
    private int _refusals;

    /// <summary>Google refused a moment ago: nothing is asked before the pause ends.</summary>
    public bool IsPaused => DateTime.UtcNow < _pausedUntil;

    /// <summary>Songs (<see cref="VideoCandidate.Kind"/> "song") or videos ("clip"). Throws when offline.</summary>
    public async Task<List<VideoCandidate>> SearchAsync(string query, bool songs, CancellationToken ct = default)
    {
        if (IsPaused) throw new HttpRequestException("Paused after a refusal");
        if (query.Length > 150) query = query[..150];
        var body = JsonSerializer.Serialize(new
        {
            context = new { client = new { clientName = "WEB_REMIX", clientVersion = "1.20261201.01.00", hl = "en", gl = CatalogSearchService.Country() } },
            query,
            @params = songs ? Songs : Clips,
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://music.youtube.com/youtubei/v1/search?prettyPrint=false")
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var r = await http.CreateClient().SendAsync(request, timeout.Token).ConfigureAwait(false);
        if ((int)r.StatusCode is 403 or 429)
        {
            // A phone changes network all day: two minutes at first, an hour when it insists.
            var pause = TimeSpan.FromMinutes(PauseMinutes[Math.Min(_refusals++, PauseMinutes.Length - 1)]);
            if (r.Headers.RetryAfter?.Delta is { } asked && asked > pause) pause = asked;
            _pausedUntil = DateTime.UtcNow + pause;
        }
        r.EnsureSuccessStatusCode();
        _refusals = 0;
        return Parse(await r.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false), songs ? "song" : "clip");
    }

    /// <summary>The songs found, as tracks to list: more names than Apple's catalogue, small artists included.</summary>
    public async Task<List<Track>> TracksAsync(string query, CancellationToken ct = default) =>
        (await SearchAsync(query, songs: true, ct).ConfigureAwait(false)).Select(ToTrack).ToList();

    public static Track ToTrack(VideoCandidate c)
    {
        var t = new Track
        {
            Id = "ytmusic:" + c.Id, Title = c.Title, Artist = c.Channel, Album = c.Album, AlbumArtUrl = c.ThumbnailUrl,
            DurationMs = (long)(c.Seconds * 1000), Source = CatalogSearchService.SourceName,
        };
        var q = $"{t.Artist} {t.Title}";
        foreach (var platform in LinkBuilder.StreamingPlatforms) LinkBuilder.Add(t, platform, LinkBuilder.SearchUrl(platform, q));
        LinkBuilder.Add(t, "YouTube", "https://www.youtube.com/watch?v=" + c.Id);
        return t;
    }

    /// <summary>Reads the answer's rows wherever they are in it (its layout moves often). Untrusted.</summary>
    public static List<VideoCandidate> Parse(string json, string kind)
    {
        var list = new List<VideoCandidate>();
        if (string.IsNullOrWhiteSpace(json) || json.Length > 5_000_000) return list;
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 128 });
        foreach (var row in Find(doc.RootElement, "musicResponsiveListItemRenderer"))
        {
            if (Get(row, "playlistItemData", "videoId") is not { ValueKind: JsonValueKind.String } idEl || idEl.GetString() is not { } id || !YouTubeVideoService.IsVideoId(id)) continue;
            if (Get(row, "flexColumns") is not { ValueKind: JsonValueKind.Array } columns) continue;
            var texts = columns.EnumerateArray().Select(c => Runs(c)).ToList();
            if (texts.Count < 2 || texts[0].Count == 0) continue;
            // "Artist, Artist • Album • 4:08" for a song, "Channel • 652M views • 4:20" for a clip.
            var parts = string.Concat(texts[1]).Split(" • ", StringSplitOptions.TrimEntries);
            var length = Length.Match(parts[^1]);
            if (!length.Success || parts.Length < 2) continue;
            int N(int g) => length.Groups[g].Success ? int.Parse(length.Groups[g].Value) : 0;
            list.Add(new VideoCandidate
            {
                Id = id, Kind = kind, Title = string.Concat(texts[0]), Channel = parts[0], Album = kind == "song" && parts.Length > 2 ? parts[1] : "",
                Seconds = N(1) * 3600 + N(2) * 60 + N(3), ThumbnailUrl = Picture(row, kind, id),
            });
        }
        return list;
    }

    private static string Picture(JsonElement row, string kind, string id)
    {
        if (kind != "song") return $"https://i.ytimg.com/vi/{id}/mqdefault.jpg";
        var url = Find(row, "thumbnails").Where(t => t.ValueKind == JsonValueKind.Array).SelectMany(t => t.EnumerateArray())
            .Select(t => Get(t, "url") is { ValueKind: JsonValueKind.String } u ? u.GetString()! : "").LastOrDefault(u => u.Length > 0) ?? "";
        return ShazamRecognitionService.HttpsOnly(Regex.Replace(url, @"=w\d+-h\d+", "=w600-h600"));
    }

    private static List<string> Runs(JsonElement column) =>
        Get(column, "musicResponsiveListItemFlexColumnRenderer", "text", "runs") is { ValueKind: JsonValueKind.Array } runs
            ? runs.EnumerateArray().Select(r => Get(r, "text") is { ValueKind: JsonValueKind.String } s ? s.GetString()! : "").ToList() : new();

    private static JsonElement? Get(JsonElement e, params string[] path)
    {
        foreach (var name in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e)) return null;
        return e;
    }

    private static IEnumerable<JsonElement> Find(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                if (p.NameEquals(name)) yield return p.Value;
                else foreach (var x in Find(p.Value, name)) yield return x;
        else if (e.ValueKind == JsonValueKind.Array)
            foreach (var i in e.EnumerateArray())
                foreach (var x in Find(i, name)) yield return x;
    }

    private static readonly string[] Variants =
    {
        "cover", "karaoke", "live", "reaction", "remix", "8d", "slowed", "reverb", "sped", "nightcore", "instrumental", "tutorial", "lesson",
        "acapella", "hardtekk", "phonk", "tribute", "made famous", "paroles", "lyrics", "mashup", "extended",
    };
    // Whole words: "Discovery" and "Recovery" are albums, not covers.
    private static readonly Regex VariantWord = new($@"(?<![\p{{L}}\p{{N}}])({string.Join('|', Variants)})(?:s|es|ed)?(?![\p{{L}}\p{{N}}])", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What makes it another version ("live", "cover"…), in a title or an album's name.</summary>
    public static HashSet<string> VariantsIn(string text) => VariantWord.Matches(text).Select(m => m.Groups[1].Value.ToLowerInvariant()).ToHashSet();

    /// <summary>
    /// The right version first: same title, same artist, and the length of the song. Other songs, covers and remixes are
    /// dropped, unless the song looked for is itself one.
    /// </summary>
    public static List<VideoCandidate> Best(IEnumerable<VideoCandidate> found, Track track)
    {
        string title = Fold(TrackExtrasService.CleanTitle(track.Title)), full = Fold(track.Title), artist = Fold(TrackExtrasService.MainArtist(track.Artist)), everyone = Fold(track.Artist);
        double length = track.DurationMs / 1000.0;
        var wanted = VariantsIn($"{track.Title} | {track.Artist} | {track.Album}");
        int Score(VideoCandidate c, int index)
        {
            string t = Fold(TrackExtrasService.CleanTitle(c.Title)), all = Fold(c.Title), by = Fold(c.Channel);
            if (title.Length == 0 || !all.Contains(title)) return -1;
            double off = length > 0 && c.Seconds > 0 ? Math.Abs(c.Seconds - length) : 1000;
            bool byArtist = by.Length > 0 && artist.Length > 0 && (by.Contains(artist) || everyone.Contains(by));
            // Another alphabet for the name: only the exact length vouches for it.
            if (!byArtist && !all.Contains(artist) && !(t == title && off <= 1.5 && c.Kind == "song")) return -1;
            if (!VariantsIn($"{c.Title} | {c.Album}").IsSubsetOf(wanted)) return -1;
            int s = 100 - index + (t == title ? 40 : 0) + (all == full ? 6 : 0) + (byArtist ? 40 : 0);
            // A clip has its own length; a song must have the song's.
            return s + (c.Kind == "song" ? (off <= 2 ? 60 : off <= 5 ? 30 : off <= 15 || off == 1000 ? 0 : -60) : off <= 3 ? 12 : off <= 40 ? 6 : 0);
        }
        return found.Select((c, i) => (c, s: Score(c, i))).Where(x => x.s > 0).OrderByDescending(x => x.s).Select(x => x.c).ToList();
    }

    /// <summary>A clip put online by the artist, not by a fan.</summary>
    public static bool IsOfficial(VideoCandidate c, Track track) =>
        Fold(c.Channel) is { Length: > 0 } by && Fold(TrackExtrasService.MainArtist(track.Artist)) is { Length: > 0 } a && (by.Contains(a) || Fold(track.Artist).Contains(by));

    private static string Fold(string? s) => DeezerCatalogService.Fold(s);
}
