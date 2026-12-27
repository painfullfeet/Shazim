using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Podcasts;

/// <summary>A podcast: from Apple's directory (with an Id) or from an imported list (its feed only).</summary>
public sealed class PodcastShow
{
    /// <summary>Apple's number for it, or "".</summary>
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string FeedUrl { get; set; } = "";
    public string ArtworkUrl { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>When its latest episode came out, and when the user last opened its page.</summary>
    public DateTime LatestUtc { get; set; }
    public DateTime SeenUtc { get; set; }
    [JsonIgnore] public bool HasNew => LatestUtc > SeenUtc;

    public bool Same(PodcastShow other) =>
        Id.Length > 0 && Id == other.Id || FeedUrl.Length > 0 && string.Equals(FeedUrl, other.FeedUrl, StringComparison.OrdinalIgnoreCase);
}

public sealed class PodcastEpisode
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string AudioUrl { get; set; } = "";
    public DateTime PublishedUtc { get; set; }
    public int DurationSeconds { get; set; }
    public string Description { get; set; } = "";
    public string ArtworkUrl { get; set; } = "";
}

/// <summary>An episode the user started or downloaded: where they are in it, and its file.</summary>
public sealed class EpisodeState
{
    public PodcastShow Show { get; set; } = new();
    public PodcastEpisode Episode { get; set; } = new();
    public double Position { get; set; }
    public double Duration { get; set; }
    public bool Done { get; set; }
    /// <summary>Name of the downloaded file in the podcasts folder, or "".</summary>
    public string File { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }

    [JsonIgnore] public bool InProgress => !Done && Position > 0;

    /// <summary>The episode as a "track" for the player bar.</summary>
    public Track ToTrack() => new()
    {
        Id = Episode.Id, Title = Episode.Title, Artist = Show.Title, Source = "podcast",
        AlbumArtUrl = Episode.ArtworkUrl.StartsWith("https://", StringComparison.Ordinal) ? Episode.ArtworkUrl : Show.ArtworkUrl,
        DurationMs = (long)((Duration > 0 ? Duration : Episode.DurationSeconds) * 1000),
    };
}

/// <summary>The podcast's publisher keeps its feed to a few apps: nobody's connection is at fault.</summary>
public sealed class PodcastWithoutFeedException() : IOException("This podcast has no public feed");

/// <summary>
/// Podcasts: search and charts from Apple's public directory (no key), episodes from each podcast's own RSS feed.
/// Podcasts followed, places reached and downloads stay on this device (podcasts.json and the "podcasts" folder).
/// </summary>
public sealed class PodcastService
{
    public const string TrackPrefix = "podcast:";
    public static bool IsPodcast(Track? t) => t?.Id.StartsWith(TrackPrefix, StringComparison.Ordinal) == true;

    /// <summary>Apple's genres shown as filters.</summary>
    public static readonly (string Key, int Id)[] Genres =
    {
        ("news", 1489), ("comedy", 1303), ("crime", 1488), ("society", 1324), ("history", 1487), ("sport", 1545),
        ("science", 1533), ("tech", 1318), ("business", 1321), ("health", 1512), ("music", 1310), ("kids", 1305),
    };

    public static readonly double[] Speeds = { 0.8, 1, 1.2, 1.5, 1.75, 2 };

    private const string UserAgent = "Shazim/3 (podcast player)";
    private const int MaxStates = 500;
    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<PodcastService> _logger;
    private readonly string _folder;
    private readonly string _file;
    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime Utc, object Value)> _cache = new();
    private readonly Dictionary<string, (double Progress, CancellationTokenSource Cancel)> _downloads = new();
    private Store? _store;

    private sealed class Store
    {
        public List<PodcastShow> Shows { get; set; } = new();
        public List<EpisodeState> Episodes { get; set; } = new();
        public double Speed { get; set; } = 1;
    }

    public PodcastService(IAppHttpClientFactory http, ILogger<PodcastService> logger) : this(http, logger, AppPaths.DataDirectory) { }

    public PodcastService(IAppHttpClientFactory http, ILogger<PodcastService> logger, string dataFolder)
    {
        _http = http;
        _logger = logger;
        _folder = Path.Combine(dataFolder, "podcasts");
        _file = Path.Combine(dataFolder, "podcasts.json");
    }

    /// <summary>A podcast was followed or left, or has new episodes. Any thread.</summary>
    public event EventHandler? ShowsChanged;
    /// <summary>The place, the download or the state of an episode changed (its id). Any thread.</summary>
    public event Action<string>? EpisodeChanged;

    // ===== Apple's directory =====

    public async Task<List<PodcastShow>> SearchAsync(string query, string country, CancellationToken ct = default) =>
        ParseLookup(await JsonAsync($"https://itunes.apple.com/search?media=podcast&limit=50&country={Country(country)}&term={Uri.EscapeDataString(query.Trim())}", ct).ConfigureAwait(false));

    /// <summary>The 50 most popular podcasts of a country, in a genre (0: all).</summary>
    public async Task<List<PodcastShow>> TopAsync(string country, int genre = 0, CancellationToken ct = default) =>
        ParseChart(await JsonAsync($"https://itunes.apple.com/{Country(country)}/rss/toppodcasts/limit=50{(genre > 0 ? "/genre=" + genre : "")}/json", ct).ConfigureAwait(false));

    private static string Country(string code) => code.Length == 2 && code.All(char.IsAsciiLetter) ? code.ToLowerInvariant() : "fr";

    /// <summary>Apple's search and lookup answers. Some have no feed there (all of Radio France's): <see cref="EpisodesAsync"/> looks elsewhere.</summary>
    public static List<PodcastShow> ParseLookup(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results)) return new();
        return results.EnumerateArray().Select(r => new PodcastShow
        {
            Id = r.TryGetProperty("collectionId", out var id) ? id.ToString() : "",
            Title = Text(r, "collectionName"),
            Author = Text(r, "artistName"),
            FeedUrl = PodcastFeed.Web(Text(r, "feedUrl")),
            ArtworkUrl = Text(r, "artworkUrl600"),
            Genre = Text(r, "primaryGenreName"),
            LatestUtc = DateTimeOffset.TryParse(Text(r, "releaseDate"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.UtcDateTime : default,
        }).Where(s => (s.FeedUrl.Length > 0 || s.Id.Length > 0) && s.Title.Length > 0).ToList();

        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    }

    /// <summary>Apple's charts: no feed there, <see cref="EpisodesAsync"/> asks for it when a podcast is opened.</summary>
    public static List<PodcastShow> ParseChart(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("feed", out var feed) || !feed.TryGetProperty("entry", out var entry)) return new();
        // A chart of one podcast is an object, not a list.
        var entries = entry.ValueKind == JsonValueKind.Array ? entry.EnumerateArray().ToList() : new List<JsonElement> { entry };
        return entries.Select(e => new PodcastShow
        {
            Id = e.TryGetProperty("id", out var id) && id.TryGetProperty("attributes", out var a) && a.TryGetProperty("im:id", out var n) ? n.GetString() ?? "" : "",
            Title = Label(e, "im:name"),
            Author = Label(e, "im:artist"),
            Description = PodcastFeed.PlainText(Label(e, "summary")),
            Genre = e.TryGetProperty("category", out var c) && c.TryGetProperty("attributes", out var ca) && ca.TryGetProperty("label", out var cl) ? cl.GetString() ?? "" : "",
            ArtworkUrl = e.TryGetProperty("im:image", out var im) && im.ValueKind == JsonValueKind.Array && im.GetArrayLength() > 0
                ? (im[im.GetArrayLength() - 1].GetProperty("label").GetString() ?? "").Replace("170x170bb.png", "600x600bb.jpg", StringComparison.Ordinal) : "",
        }).Where(s => s.Id.Length > 0 && s.Title.Length > 0).ToList();

        static string Label(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetProperty("label", out var l) ? l.GetString() ?? "" : "";
    }

    /// <summary>An answer of Apple, kept an hour: they allow about 20 requests a minute.</summary>
    private async Task<string> JsonAsync(string url, CancellationToken ct)
    {
        if (Cached<string>(url, TimeSpan.FromHours(1)) is { } known) return known;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var resp = await SendAsync(url, timeout.Token).ConfigureAwait(false);
        var json = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        Keep(url, json);
        return json;
    }

    private async Task<HttpResponseMessage> SendAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        var resp = await _http.CreateClient().SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (resp.IsSuccessStatusCode) return resp;
        resp.Dispose();
        throw new HttpRequestException($"HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
    }

    private T? Cached<T>(string key, TimeSpan age) where T : class
    {
        lock (_lock) return _cache.TryGetValue(key, out var c) && DateTime.UtcNow - c.Utc < age ? c.Value as T : null;
    }

    private void Keep(string key, object value)
    {
        lock (_lock)
        {
            // ponytail: the oldest answer goes after 30; a feed with thousands of episodes is a few MB.
            if (_cache.Count >= 30) _cache.Remove(_cache.MinBy(c => c.Value.Utc).Key);
            _cache[key] = (DateTime.UtcNow, value);
        }
    }

    // ===== Episodes =====

    /// <summary>
    /// The podcast's episodes, newest first, from its feed (kept 15 minutes). Fills what <paramref name="show"/> lacks:
    /// its feed (charts give none), author, picture and description.
    /// </summary>
    public async Task<List<PodcastEpisode>> EpisodesAsync(PodcastShow show, CancellationToken ct = default)
    {
        if (show.FeedUrl.Length == 0)
        {
            var found = ParseLookup(await JsonAsync($"https://itunes.apple.com/lookup?id={Uri.EscapeDataString(show.Id)}", ct).ConfigureAwait(false)).FirstOrDefault();
            show.FeedUrl = found is { FeedUrl.Length: > 0 } ? found.FeedUrl : await FeedElsewhereAsync(show, ct).ConfigureAwait(false) ?? throw new PodcastWithoutFeedException();
        }
        if (Cached<PodcastFeed.Content>(show.FeedUrl, TimeSpan.FromMinutes(15)) is not { } feed)
        {
            feed = await ReadFeedAsync(show.FeedUrl, int.MaxValue, ct).ConfigureAwait(false);
            Keep(show.FeedUrl, feed);
        }
        Complete(show, feed);
        return feed.Episodes;
    }

    /// <summary>
    /// The feed of a podcast Apple lists without one, from two open directories (no key): fyyd.de, then gpodder.net.
    /// Same title and same author only. Null when neither knows it; throws when neither answers.
    /// </summary>
    private async Task<string?> FeedElsewhereAsync(PodcastShow show, CancellationToken ct)
    {
        var title = Uri.EscapeDataString(show.Title);
        Exception? failed = null;
        int answers = 0;
        foreach (var url in new[] { "https://api.fyyd.de/0.2/search/podcast?count=10&title=" + title, "https://gpodder.net/search.json?q=" + title })
        {
            try
            {
                if (ParseDirectory(await JsonAsync(url, ct).ConfigureAwait(false), show) is { } feed) return feed;
                answers++;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested) { failed = ex; }
        }
        return answers > 0 ? null : throw new HttpRequestException("No podcast directory answers", failed);
    }

    /// <summary>Reads fyyd's answer ({"data":[{title, author, xmlURL}]}) or gpodder's ([{title, author, url}]). Untrusted.</summary>
    public static string? ParseDirectory(string json, PodcastShow show)
    {
        using var doc = JsonDocument.Parse(json);
        var list = doc.RootElement;
        if (list.ValueKind == JsonValueKind.Object && !list.TryGetProperty("data", out list) || list.ValueKind != JsonValueKind.Array) return null;
        foreach (var e in list.EnumerateArray())
        {
            string Text(string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            string author = Text("author"), feed = PodcastFeed.Web(Text("xmlURL") is { Length: > 0 } x ? x : Text("url"));
            if (feed.Length == 0 || Catalog.DeezerCatalogService.Fold(Text("title")) != Catalog.DeezerCatalogService.Fold(show.Title)) continue;
            // "France Inter" and "France Inter (podcast@radiofrance.com)", "Radio France".
            if (author.Length > 0 && show.Author.Length > 0 && !Words(author).Overlaps(Words(show.Author))) continue;
            return feed.Replace("http://radiofrance-podcast.net/", "https://radiofrance-podcast.net/", StringComparison.Ordinal);
        }
        return null;

        static HashSet<string> Words(string s) => s.Split(new[] { ' ', '-', '(', ')', ',', '@', '.', '\'', '’' }, StringSplitOptions.RemoveEmptyEntries).Select(Catalog.DeezerCatalogService.Fold).Where(w => w.Length > 3).ToHashSet();
    }

    private async Task<PodcastFeed.Content> ReadFeedAsync(string url, int max, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60)); // some feeds weigh 20 MB
        using var resp = await SendAsync(url, timeout.Token).ConfigureAwait(false);
        await using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        // Reading thousands of episodes takes a while: never on the caller's thread (the interface).
        return await Task.Run(() => PodcastFeed.ReadAsync(stream, url, max, timeout.Token), timeout.Token).ConfigureAwait(false);
    }

    private static void Complete(PodcastShow show, PodcastFeed.Content feed)
    {
        if (show.Title.Length == 0) show.Title = feed.Title;
        if (show.Author.Length == 0) show.Author = feed.Author;
        if (show.ArtworkUrl.Length == 0) show.ArtworkUrl = feed.ArtworkUrl;
        if (show.Description.Length == 0) show.Description = feed.Description;
        if (feed.Episodes.Count > 0 && feed.Episodes[0].PublishedUtc > show.LatestUtc) show.LatestUtc = feed.Episodes[0].PublishedUtc;
    }

    // ===== Podcasts followed =====

    public IReadOnlyList<PodcastShow> Followed() { lock (_lock) return Data.Shows.ToList(); }
    public bool IsFollowed(PodcastShow show) { lock (_lock) return Data.Shows.Any(s => s.Same(show)); }
    /// <summary>How many followed podcasts have an episode the user has not seen yet.</summary>
    public int NewCount { get { lock (_lock) return Data.Shows.Count(s => s.HasNew); } }

    public void SetFollowed(PodcastShow show, bool followed)
    {
        lock (_lock)
        {
            Data.Shows.RemoveAll(s => s.Same(show));
            if (followed)
            {
                show.SeenUtc = DateTime.UtcNow;
                Data.Shows.Insert(0, show);
            }
            Save();
        }
        ShowsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The user opened the podcast's page: its episodes are no longer "new".</summary>
    public void MarkSeen(PodcastShow show)
    {
        lock (_lock)
        {
            if (Data.Shows.FirstOrDefault(s => s.Same(show)) is not { HasNew: true } mine) return;
            mine.SeenUtc = DateTime.UtcNow > mine.LatestUtc ? DateTime.UtcNow : mine.LatestUtc;
            Save();
        }
        ShowsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Asks when each followed podcast last published: one request to Apple per hundred podcasts, and the start of
    /// the feed for those Apple does not know.
    /// </summary>
    public async Task CheckNewAsync(CancellationToken ct = default)
    {
        var shows = Followed();
        var latest = new List<(PodcastShow Show, DateTime Utc)>();
        foreach (var batch in shows.Where(s => s.Id.Length > 0).Chunk(100))
        {
            using var resp = await SendAsync("https://itunes.apple.com/lookup?id=" + string.Join(',', batch.Select(s => Uri.EscapeDataString(s.Id))), ct).ConfigureAwait(false);
            foreach (var found in ParseLookup(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)))
                if (batch.FirstOrDefault(s => s.Id == found.Id) is { } mine) latest.Add((mine, found.LatestUtc));
        }
        foreach (var show in shows.Where(s => s.Id.Length == 0))
        {
            try
            {
                // ponytail: a feed sorted from the oldest episode is not noticed here; read it whole if that matters.
                var feed = await ReadFeedAsync(show.FeedUrl, 3, ct).ConfigureAwait(false);
                lock (_lock) Complete(show, feed);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or System.Xml.XmlException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogInformation("Podcast feed not read: {Message}", ex.Message);
            }
        }
        lock (_lock)
        {
            foreach (var (show, utc) in latest) if (utc > show.LatestUtc) show.LatestUtc = utc;
            Save();
        }
        ShowsChanged?.Invoke(this, EventArgs.Empty);
    }

    public string ExportOpml() => PodcastFeed.ToOpml(Followed());

    /// <summary>Follows the podcasts of an OPML file; returns how many were new.</summary>
    public int ImportOpml(string text)
    {
        var shows = PodcastFeed.FromOpml(text);
        int added = 0;
        lock (_lock)
        {
            foreach (var s in shows.Where(s => !Data.Shows.Any(s.Same)))
            {
                s.SeenUtc = DateTime.UtcNow;
                Data.Shows.Add(s);
                added++;
            }
            if (added > 0) Save();
        }
        if (added > 0) ShowsChanged?.Invoke(this, EventArgs.Empty);
        return added;
    }

    // ===== Places reached =====

    public double Speed
    {
        get { lock (_lock) return Data.Speed; }
        set { lock (_lock) { Data.Speed = Math.Clamp(value, 0.5, 3); Save(); } }
    }

    public EpisodeState? Find(string episodeId) { lock (_lock) return Data.Episodes.FirstOrDefault(e => e.Episode.Id == episodeId); }
    /// <summary>Every episode started or downloaded, by its id (to fill a long list at once).</summary>
    public Dictionary<string, EpisodeState> States() { lock (_lock) return Data.Episodes.ToDictionary(e => e.Episode.Id); }
    /// <summary>Episodes started and not finished, the last one listened to first.</summary>
    public IReadOnlyList<EpisodeState> InProgress() { lock (_lock) return Data.Episodes.Where(e => e.InProgress).OrderByDescending(e => e.UpdatedUtc).ToList(); }
    public IReadOnlyList<EpisodeState> Downloaded() { lock (_lock) return Data.Episodes.Where(e => FileOf(e) != null).OrderByDescending(e => e.UpdatedUtc).ToList(); }

    /// <summary>The episode's record, created the first time: the player finds it again by its id.</summary>
    public EpisodeState Remember(PodcastShow show, PodcastEpisode episode)
    {
        lock (_lock)
        {
            if (Data.Episodes.FirstOrDefault(e => e.Episode.Id == episode.Id) is { } known)
            {
                known.Episode = episode; // hosts change their addresses, authors their texts
                return known;
            }
            var state = new EpisodeState { Show = show, Episode = episode, UpdatedUtc = DateTime.UtcNow };
            Data.Episodes.Add(state);
            // Downloads always stay; the oldest places go first.
            foreach (var old in Data.Episodes.Where(e => e.File.Length == 0).OrderByDescending(e => e.UpdatedUtc).Skip(MaxStates).ToList()) Data.Episodes.Remove(old);
            return state;
        }
    }

    /// <summary>Saves the place reached. In the last 30 seconds (or 2 %, for long ones) the episode counts as finished.</summary>
    public void SavePosition(string episodeId, double position, double duration)
    {
        lock (_lock)
        {
            if (Find(episodeId) is not { } e || !double.IsFinite(position) || !double.IsFinite(duration)) return;
            if (duration > 0) e.Duration = duration;
            e.Done = duration > 0 && position >= duration - Math.Min(Math.Max(30, duration * 0.02), duration * 0.1);
            e.Position = e.Done ? 0 : Math.Max(0, position);
            e.UpdatedUtc = DateTime.UtcNow;
            Save();
        }
        EpisodeChanged?.Invoke(episodeId);
    }

    public void SetDone(string episodeId, bool done)
    {
        lock (_lock)
        {
            if (Find(episodeId) is not { } e) return;
            e.Done = done;
            e.Position = 0;
            Save();
        }
        EpisodeChanged?.Invoke(episodeId);
    }

    // ===== Downloads =====

    /// <summary>The downloaded file, or null (never downloaded, or deleted by hand).</summary>
    public string? FileOf(EpisodeState? e) =>
        e is { File.Length: > 0 } && Path.Combine(_folder, Path.GetFileName(e.File)) is var path && File.Exists(path) ? path : null;

    /// <summary>0 to 1 while the episode is being downloaded, else null.</summary>
    public double? DownloadProgress(string episodeId) { lock (_lock) return _downloads.TryGetValue(episodeId, out var d) ? d.Progress : null; }

    public void CancelDownload(string episodeId) { lock (_lock) if (_downloads.TryGetValue(episodeId, out var d)) d.Cancel.Cancel(); }

    /// <summary>Downloads an episode. False when cancelled; throws when the host or the disk refuses.</summary>
    public async Task<bool> DownloadAsync(PodcastShow show, PodcastEpisode episode)
    {
        var state = Remember(show, episode);
        if (FileOf(state) != null) return true;
        using var cancel = new CancellationTokenSource();
        lock (_lock) if (!_downloads.TryAdd(episode.Id, (0, cancel))) return false;
        EpisodeChanged?.Invoke(episode.Id);
        var name = episode.Id[TrackPrefix.Length..];
        var part = Path.Combine(_folder, name + ".part");
        try
        {
            Directory.CreateDirectory(_folder);
            using var resp = await SendAsync(episode.AudioUrl, cancel.Token).ConfigureAwait(false);
            var type = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (type.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) throw new HttpRequestException("The host sent a page, not the episode");
            long total = resp.Content.Headers.ContentLength ?? 0, done = 0;
            await using (var from = await resp.Content.ReadAsStreamAsync(cancel.Token).ConfigureAwait(false))
            await using (var to = File.Create(part))
            {
                var buffer = new byte[128 * 1024];
                double shown = 0;
                while (true)
                {
                    // A host that stops answering must not leave a download pending for ever.
                    int n = await from.ReadAsync(buffer, cancel.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancel.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    await to.WriteAsync(buffer.AsMemory(0, n), cancel.Token).ConfigureAwait(false);
                    done += n;
                    if (total <= 0 || (double)done / total - shown < 0.01) continue;
                    shown = (double)done / total;
                    lock (_lock) _downloads[episode.Id] = (shown, cancel);
                    EpisodeChanged?.Invoke(episode.Id);
                }
            }
            if (done == 0 || total > 0 && done != total) throw new IOException("The download stopped before the end");
            var file = name + Extension(type, episode.AudioUrl);
            File.Move(part, Path.Combine(_folder, file), overwrite: true);
            lock (_lock)
            {
                state.File = file;
                state.UpdatedUtc = DateTime.UtcNow;
                if (!Data.Episodes.Contains(state)) Data.Episodes.Add(state);
                Save();
            }
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return false; }
        finally
        {
            try { File.Delete(part); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            lock (_lock) _downloads.Remove(episode.Id);
            EpisodeChanged?.Invoke(episode.Id);
        }
    }

    /// <summary>Windows and Android choose the decoder from it.</summary>
    private static string Extension(string type, string url) => type.ToLowerInvariant() switch
    {
        "audio/mpeg" or "audio/mp3" => ".mp3",
        "audio/mp4" or "audio/x-m4a" or "audio/m4a" or "audio/aac" => ".m4a",
        "audio/ogg" or "audio/opus" => ".ogg",
        _ => Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant() is var ext && ext is (".m4a" or ".mp4" or ".aac" or ".ogg" or ".opus") ? ext : ".mp3",
    };

    /// <summary>Deletes the file; the place reached is kept. False when the file is in use.</summary>
    public bool DeleteDownload(string episodeId)
    {
        lock (_lock)
        {
            if (Find(episodeId) is not { } e) return true;
            try { if (FileOf(e) is { } path) File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            e.File = "";
            Save();
        }
        EpisodeChanged?.Invoke(episodeId);
        return true;
    }

    // ===== On disk =====

    private Store Data
    {
        get
        {
            if (_store != null) return _store;
            try { _store = File.Exists(_file) ? JsonSerializer.Deserialize<Store>(File.ReadAllText(_file)) : null; }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _logger.LogInformation("Podcasts not read: {Message}", ex.Message);
                // Kept aside: saving would otherwise erase the podcasts followed.
                try { File.Copy(_file, _file + ".bad", overwrite: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return _store ??= new Store();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(Data));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogInformation("Podcasts not saved: {Message}", ex.Message); }
    }
}
