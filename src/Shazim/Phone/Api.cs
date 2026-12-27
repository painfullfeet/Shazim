using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Shazim.Core;
using Shazim.Core.Catalog;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Lyrics;
using Shazim.Core.Models;
using Shazim.Core.Podcasts;
using Shazim.Core.Radio;
using Shazim.Core.Recognition;
using Shazim.Core.Services;
using Shazim.Core.Video;
using Shazim.Data.Repositories;

namespace Kelzik;

/// <summary>What the page asks the phone (or the Dev host) itself.</summary>
public interface IDevice
{
    Task<bool> AskMicrophoneAsync();
    void OpenLink(string url);
    void Share(string text);
    void KeepScreenOn(bool on);
    void PickFile();
    void Minimize();
    void FullScreen(bool on);
    /// <summary>The songs already on the phone; null when the user does not allow it.</summary>
    Task<List<Track>?> MusicOnPhoneAsync();
    /// <summary>Where downloaded songs go.</summary>
    string MusicFolder { get; }
    void FileAdded(string path);
}

/// <summary>
/// The app behind the page: every call of app.js arrives here, on the same code as Shazim for Windows (recognition,
/// library, lyrics, podcasts, radios). Nothing here knows Android, so the Dev host runs it on the PC too.
/// </summary>
public sealed class Api
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private static readonly string[] Languages = { "fr", "en", "es", "de" };

    private readonly IDevice _device;
    private readonly LibraryService _library;
    private readonly IdentificationService _identify;
    private readonly ShazamRecognitionService _shazam;
    private readonly PendingShazamService _pending;
    private readonly LyricsService _lyrics;
    private readonly CatalogSearchService _catalog;
    private readonly ChartsService _charts;
    private readonly YouTubeVideoService _videos;
    private readonly RadioService _radio;
    private readonly PodcastService _podcasts;
    private readonly Dictionary<string, string> _texts;
    private readonly DeezerCatalogService _deezer;
    private readonly MusicSearch _search;
    private readonly SimilarSongs _similar;
    private readonly FreeMusicService _free;
    private readonly Shazim.Core.Library.PlaylistService _playlists = new();
    private readonly LyricsOffsets _offsets = new();

    public Downloads Downloads { get; }
    /// <summary>What a widget asked for, for the page to do when it opens.</summary>
    public string Go { get; set; } = "";
    private CancellationTokenSource? _listening;
    private static string KeyFile => Path.Combine(AppPaths.DataDirectory, "youtube-key.txt");
    private string? _youtubeKey;

    public Playback Player { get; }

    /// <summary>Something the page must know: name and data. Raised on any thread.</summary>
    public event Action<string, object?>? Event;

    public Api(IAudioCaptureService microphone, IAudioEngine engine, IDevice device)
    {
        _device = device;
        _texts = LoadTexts();
        CoreText.Resolver = key => _texts.GetValueOrDefault(key);
        var http = new Http();
        _library = new(SqliteTrackRepository.ForFile(AppPaths.DatabaseFile, new FileLogger<SqliteTrackRepository>()), new FileLogger<LibraryService>());
        _shazam = new(http, new FileLogger<ShazamRecognitionService>());
        _pending = new(_library, new FileLogger<PendingShazamService>());
        _identify = new(microphone, _shazam, _library, new DeduplicationService(new FileLogger<DeduplicationService>()), new FileLogger<IdentificationService>(), _pending);
        _lyrics = new(http, new FileLogger<LyricsService>(), Path.Combine(AppPaths.DataDirectory, "lyrics"), () => LyricsService.Providers.Best, null, (t, ct) => _videos!.SongSecondsAsync(t, ct));
        _catalog = new(http, new FileLogger<CatalogSearchService>());
        _charts = new(http, new FileLogger<ChartsService>());
        _videos = new(http, new FileLogger<YouTubeVideoService>(), () => _youtubeKey ??= File.Exists(KeyFile) ? File.ReadAllText(KeyFile) : "");
        _radio = new(http, new FileLogger<RadioService>());
        _podcasts = new(http, new FileLogger<PodcastService>());
        _deezer = new(http, new FileLogger<DeezerCatalogService>());
        _search = new(_catalog, _deezer, _videos);
        _similar = new(_deezer);
        _free = new(http);
        Downloads = new(http, Path.Combine(AppPaths.DataDirectory, "music.json"), () => device.MusicFolder, device.FileAdded);
        Downloads.Changed += id => Event?.Invoke("download", new { id, state = Kept(id) });
        Player = new(engine, _podcasts) { FileOf = t => Downloads.FileOf(t.Id) };
        Player.Changed += () => Event?.Invoke("player", PlayerState());
        _podcasts.EpisodeChanged += id => Event?.Invoke("episode", new { id, state = State(_podcasts.Find(id)) });
        _podcasts.ShowsChanged += (_, _) => Event?.Invoke("shows", _podcasts.NewCount);
    }

    private sealed class Http : IAppHttpClientFactory
    {
        private readonly HttpClient _client = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5), AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10),
        }) { Timeout = Timeout.InfiniteTimeSpan }; // each service sets its own
        public HttpClient CreateClient() => _client;
    }

    // ===== Files of the page =====

    /// <summary>A file of the page (embedded in the app), or null.</summary>
    public static Stream? Open(string path) => Assembly.GetExecutingAssembly().GetManifestResourceStream("www/" + (path.Length == 0 ? "index.html" : path));

    public static string TypeOf(string path) => Path.GetExtension(path) switch
    {
        ".js" => "text/javascript", ".css" => "text/css", ".ttf" => "font/ttf", ".png" => "image/png", ".json" => "application/json", _ => "text/html",
    };

    public static string Language => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is var l && Languages.Contains(l) ? l : "en";

    /// <summary>The texts of Shazim for Windows, then the phone's own.</summary>
    private static Dictionary<string, string> LoadTexts()
    {
        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(Open($"strings/{Language}.json")!)!;
        foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(Open("strings/phone.json")!)![Language]) texts[k] = v;
        foreach (var k in texts.Keys.ToList()) texts[k] = texts[k].Replace("Shazim", "Kelzik");
        return texts;
    }

    // ===== Calls of the page =====

    private static T Read<T>(JsonElement a, string name) => a.GetProperty(name).Deserialize<T>(Json)!;
    private static string Text(JsonElement a, string name) => a.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";

    /// <summary>Answers one call. The player's run on the calling (main) thread, the others away from it.</summary>
    public Task<object?> CallAsync(string method, JsonElement a)
    {
        switch (method)
        {
            case "player.state": return Now(PlayerState());
            case "player.toggle": Player.Toggle(); return Now(null);
            case "player.seek": Player.Seek(a.GetProperty("to").GetDouble()); return Now(null);
            case "player.skip": Player.Skip(a.GetProperty("by").GetDouble()); return Now(null);
            case "player.speed": Player.SetSpeed(a.GetProperty("speed").GetDouble()); return Now(null);
            case "player.close": Player.Close(); return Now(null);
            case "play.episode": Player.PlayEpisode(Read<PodcastShow>(a, "show"), Read<PodcastEpisode>(a, "episode")); return Now(null);
            case "play.radio":
                var station = Read<RadioStation>(a, "station");
                Player.PlayStream(PlayKind.Radio, station.ToTrack(), station.Url);
                _ = Task.Run(() => _radio.ReportClickAsync(station));
                return Now(null);
            case "play.music": Player.PlayMusic(Read<List<Track>>(a, "list"), a.GetProperty("at").GetInt32()); return Now(null);
            case "player.next": Player.Next(a.GetProperty("by").GetInt32()); return Now(null);
            case "player.sleep": Player.Sleep(a.GetProperty("minutes").GetDouble()); return Now(null);
            case "device.full": _device.FullScreen(a.GetProperty("on").GetBoolean()); return Now(null);
            case "phone.music": return PhoneMusicAsync();
            case "play.preview":
                var track = Read<Track>(a, "track");
                Player.PlayStream(PlayKind.Preview, track, track.PreviewUrl);
                return Now(null);
            case "device.open": if (Shazim.Core.Security.LinkPolicy.Sanitize(Text(a, "url")) is { } url) _device.OpenLink(url); return Now(null);
            case "device.share": _device.Share(Text(a, "text")); return Now(null);
            case "device.screen": _device.KeepScreenOn(a.GetProperty("on").GetBoolean()); return Now(null);
            case "device.pick": _device.PickFile(); return Now(null);
            case "device.minimize": _device.Minimize(); return Now(null);
            case "identify": return IdentifyAsync();
            case "identify.stop": _listening?.Cancel(); return Now(null);
            default: return Task.Run(() => AnswerAsync(method, a));
        }
    }

    private static Task<object?> Now(object? answer) => Task.FromResult(answer);

    private async Task<object?> AnswerAsync(string method, JsonElement a) => method switch
    {
        "start" => new { go = Taken(), language = Language, texts = _texts, country = Country, genres = PodcastService.Genres.Select(g => new { g.Key, g.Id }), speeds = PodcastService.Speeds, newShows = _podcasts.NewCount },

        "library" => (await _library.SearchAsync(Text(a, "query"))).Where(t => Text(a, "filter") != "fav" || t.IsFavorite)
            .Select(t => new { track = t, count = t.DetectionCount, last = t.LastDetectedAt }).ToList(),
        "track" => await _library.GetTrackAsync(Text(a, "id")),
        "like" => await _library.LikeAsync(Read<Track>(a, "track"), a.GetProperty("on").GetBoolean()),
        "delete" => await Done(_library.DeleteTrackAsync(Text(a, "id"))),
        "pending" => await _pending.RetryAsync(_shazam),
        "lyrics" => await LyricsAsync(Read<Track>(a, "track")),
        "lyrics.nudge" => Nudge(Read<Track>(a, "track"), a.GetProperty("by").GetDouble(), a.GetProperty("clip").GetBoolean()),
        "search" => await _search.SearchAsync(Text(a, "query")),
        "artist" => await ArtistAsync(Text(a, "name")),
        "album" => await AlbumAsync(Read<CatalogAlbum>(a, "album")),
        "playlist.popular" => await _deezer.PopularPlaylistsAsync(),
        "playlist.tracks" => await _deezer.PlaylistTracksAsync(a.GetProperty("id").GetInt64()),
        "playlist.mine" => _playlists.All(),
        "playlist.create" => _playlists.Create(Text(a, "name"), Read<List<Track>>(a, "tracks")),
        "playlist.add" => _playlists.Add(Text(a, "id"), Read<Track>(a, "track")),
        "playlist.remove" => Did(() => _playlists.RemoveAt(Text(a, "id"), a.GetProperty("at").GetInt32())),
        "playlist.delete" => Did(() => _playlists.Delete(Text(a, "id"))),
        "similar" => await _similar.AfterAsync(Read<Track>(a, "track"), Read<List<Track>>(a, "known").Select(MusicSearch.Key).ToHashSet()),
        "commute" => await CommuteAsync(a.GetProperty("minutes").GetInt32(), Text(a, "from"), Read<List<Track>>(a, "phone")),
        "free.top" => await _free.TrendingAsync(),
        "free.search" => await _free.SearchAsync(Text(a, "query")),
        "free.albums" => await _free.AlbumsAsync(Text(a, "query")),
        "download" => await DownloadSongAsync(Read<Track>(a, "track")),
        "downloads" => Downloads.All().Select(k => new { track = k.Track, size = k.Size, file = Path.GetFileName(k.File) }).ToList(),
        "downloads.state" => Read<List<string>>(a, "ids").ToDictionary(id => id, Kept),
        "charts" => await _charts.TopAsync(Country, 50),
        "video" => await VideosAsync(Read<Track>(a, "track")),
        "youtube.key" => SetKey(Text(a, "key")),
        "report" => Did(Report),
        "video.clips" => await ClipsAsync(Read<Track>(a, "track")),
        "video.choose" => Choose(Read<Track>(a, "track"), Text(a, "id")),

        "radio.top" => Stations(await _radio.TopAsync(Text(a, "country"))),
        "radio.search" => Stations(await _radio.SearchAsync(Text(a, "query"), Text(a, "by") == "tag")),
        "radio.favorites" => Stations(_radio.Favorites()),
        "radio.like" => Like(Read<RadioStation>(a, "station"), a.GetProperty("on").GetBoolean()),

        "podcast.search" => Shows(await _podcasts.SearchAsync(Text(a, "query"), Country)),
        "podcast.top" => Shows(await _podcasts.TopAsync(Country, a.GetProperty("genre").GetInt32())),
        "podcast.mine" => Shows(_podcasts.Followed().OrderByDescending(s => s.HasNew).ThenByDescending(s => s.LatestUtc)),
        "podcast.progress" => _podcasts.InProgress().Select(s => Row(s.Show, s.Episode, s)).ToList(),
        "podcast.downloads" => _podcasts.Downloaded().Select(s => Row(s.Show, s.Episode, s)).ToList(),
        "podcast.show" => await ShowAsync(Read<PodcastShow>(a, "show"), a.GetProperty("from").GetInt32()),
        "podcast.follow" => Follow(Read<PodcastShow>(a, "show"), a.GetProperty("on").GetBoolean()),
        "podcast.about" => new { summary = EpisodeText.Summary(Text(a, "text")), parts = EpisodeText.Parts(Text(a, "text")) },
        "podcast.done" => MarkDone(Read<PodcastShow>(a, "show"), Read<PodcastEpisode>(a, "episode"), a.GetProperty("on").GetBoolean()),
        "podcast.download" => await DownloadAsync(Read<PodcastShow>(a, "show"), Read<PodcastEpisode>(a, "episode")),
        "podcast.check" => await Done(_podcasts.CheckNewAsync()),
        _ => throw new NotSupportedException(method),
    };

    private static async Task<object?> Done(Task work) { await work; return null; }

    private static string Country
    {
        get
        {
            try { return RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } c && c.All(char.IsAsciiLetterUpper) ? c : "FR"; }
            catch (ArgumentException) { return "FR"; }
        }
    }

    // ===== Player =====

    private object PlayerState() => new
    {
        kind = Player.Kind.ToString().ToLowerInvariant(), track = Player.Current, show = Player.Show, episode = Player.Episode,
        playing = Player.IsPlaying, waiting = Player.IsWaiting, failed = Player.HasFailed,
        position = Player.Current == null ? 0 : Player.Position, duration = Player.Current == null ? 0 : Player.Duration, speed = Player.Speed,
        next = Player.HasNext, previous = Player.HasPrevious, sleep = Player.SleepAt is { } s ? (s - DateTime.UtcNow).TotalSeconds : 0,
    };

    // ===== Recognition =====

    private async Task<object?> IdentifyAsync()
    {
        if (_listening != null) return null;
        var cancel = _listening = new CancellationTokenSource();
        try
        {
            if (!await _device.AskMicrophoneAsync()) return new { kind = "denied" };
            var o = await Task.Run(() => _identify.IdentifyAsync(new IdentifyRequest(AudioDevice.DefaultMicId, IsAuto: false),
                new Reporter(p => Event?.Invoke("listening", new { searching = p.Phase == IdentifyPhase.Searching, level = p.Level })), cancel.Token));
            return new
            {
                kind = o.Kind.ToString().ToLowerInvariant(), track = o.Track, message = o.Message, queued = o.Queued,
                // Seconds of the song that were already gone at this very moment: the lyrics start there.
                at = o.Anchor?.PositionAt(DateTime.UtcNow).TotalSeconds,
            };
        }
        finally { _listening = null; cancel.Dispose(); }
    }

    /// <summary>Unlike <see cref="Progress{T}"/>, keeps the order and no thread waiting.</summary>
    private sealed class Reporter(Action<IdentifyProgress> report) : IProgress<IdentifyProgress>
    {
        public void Report(IdentifyProgress value) => report(value);
    }

    // ===== Songs =====

    private string Taken() { var go = Go; Go = ""; return go; }
    private static object? Did(Action work) { work(); return null; }

    private async Task<object?> LyricsAsync(Track track) => await _lyrics.GetAsync(track) is not { } l ? null : new
    {
        synced = l.IsSynced, instrumental = l.IsInstrumental, source = l.Source, offset = _offsets.Get(track), clipOffset = _offsets.Get(track, clip: true), lines = l.Lines.Select(x => new { at = x.Time.TotalSeconds, text = x.Text }),
    };

    /// <summary>The user's own key for Google's official search, or "" to forget it. Whether it looks like one.</summary>
    private object SetKey(string key)
    {
        key = key.Trim();
        if (key.Length > 0 && !YouTubeVideoService.IsPlausibleKey(key)) return false;
        File.WriteAllText(KeyFile, _youtubeKey = key);
        return true;
    }

    /// <summary>The end of the app's journal, for the user to send to whomever they want.</summary>
    private void Report()
    {
        var file = Path.Combine(AppPaths.LogDirectory, "shazim.log");
        var lines = File.Exists(file) ? File.ReadLines(file).TakeLast(80).ToList() : new();
        var text = string.Join('\n', lines);
        _device.Share($"Kelzik {typeof(Api).Assembly.GetName().Version}, {Environment.OSVersion.VersionString}\n" + (text.Length > 12_000 ? text[^12_000..] : text));
    }

    private object Nudge(Track track, double by, bool clip) { if (by == 0) _offsets.Reset(track, clip); else _offsets.Add(track, by, clip); return _offsets.Get(track, clip); }

    private async Task<object> ClipsAsync(Track track)
    {
        try { var l = await _videos.FindClipsAsync(track); return l.Candidates.Where(c => c.Kind == "clip").OrderByDescending(c => c.Id == l.ChosenId).ToList(); }
        catch (YouTubeLookupException) { return Array.Empty<VideoCandidate>(); }
    }

    /// <summary>The artist's page: best songs, then every album, single and EP, then close artists.</summary>
    private async Task<object?> ArtistAsync(string name)
    {
        if (await _deezer.FindArtistAsync(name) is not { } artist) return null;
        var (top, albums, related) = (_deezer.TopTracksAsync(artist.Id, 20), _deezer.AlbumsAsync(artist.Id, 100), _deezer.RelatedAsync(artist.Id, 12));
        await Task.WhenAll(top, albums, related);
        return new { artist, top = top.Result, albums = albums.Result, related = related.Result };
    }

    private Task<List<Track>> AlbumAsync(CatalogAlbum album) => album.Kind == "free" ? _free.AlbumTracksAsync(album.Link) : _deezer.AlbumTracksAsync(album);

    private async Task<object?> PhoneMusicAsync() => await _device.MusicOnPhoneAsync();

    private object? Kept(string id) => Downloads.ProgressOf(id) is { } p ? new { progress = (double?)p, file = false } : Downloads.FileOf(id) != null ? new { progress = (double?)null, file = true } : null;

    private async Task<object?> DownloadSongAsync(Track track)
    {
        try { await Downloads.ToggleAsync(track); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { throw new IOException(_texts["podcast.download_failed"], ex); }
        return null;
    }

    /// <summary>Songs for the journey: from what is on the phone, or from the user's own songs completed by what is popular.</summary>
    private async Task<object> CommuteAsync(int minutes, string from, List<Track> phone)
    {
        var pool = Downloads.All().Select(k => k.Track).Concat(phone).ToList();
        if (from != "offline")
        {
            var mine = (await _library.SearchAsync("")).Concat(_playlists.All().SelectMany(p => p.Tracks)).Where(t => t.DurationMs > 0).DistinctBy(MusicSearch.Key).ToList();
            pool = mine;
            if (mine.Sum(t => t.DurationMs) < minutes * 60_000L * 2)
            {
                if (mine.Count > 0) pool = mine.Concat(await _similar.AfterAsync(mine[Random.Shared.Next(mine.Count)], mine.Select(MusicSearch.Key).ToHashSet(), 20)).ToList();
                if ((await _deezer.PopularPlaylistsAsync()).FirstOrDefault(p => p.Count >= 40) is { } hits) pool = pool.Concat(await _deezer.PlaylistTracksAsync(hits.Id)).ToList();
            }
        }
        return Shazim.Core.Player.Commute.Pick(pool.DistinctBy(MusicSearch.Key), minutes * 60);
    }

    // ===== For the widgets =====

    public EpisodeState? LastEpisode => _podcasts.InProgress().FirstOrDefault();
    public List<RadioStation> Favorites => _radio.Favorites().ToList();

    public void ResumePodcast() { if (LastEpisode is { } e) Player.PlayEpisode(e.Show, e.Episode); }
    public void PlayRadio(RadioStation s) => Player.PlayStream(PlayKind.Radio, s.ToTrack(), s.Url);

    private async Task<object> VideosAsync(Track track)
    {
        try { return (await _videos.FindAsync(track)).PlayOrder.ToList(); }
        catch (YouTubeLookupException ex) when (ex.Problem == YouTubeProblem.None) { return Array.Empty<VideoCandidate>(); }
    }

    private object? Choose(Track track, string id) { _videos.Choose(track, id); return null; }

    // ===== Radios =====

    private List<object> Stations(IEnumerable<RadioStation> stations) =>
        stations.Select(s => (object)new { station = s, detail = s.Detail, liked = _radio.IsFavorite(s.Id) }).ToList();

    private object? Like(RadioStation station, bool on) { _radio.SetFavorite(station, on); Event?.Invoke("radios", null); return null; }

    // ===== Podcasts =====

    private List<object> Shows(IEnumerable<PodcastShow> shows) => shows.Select(s => (object)new { show = s, isNew = s.HasNew && _podcasts.IsFollowed(s) }).ToList();

    private object? State(EpisodeState? s) => s == null ? null : new
    {
        position = s.Position, duration = s.Duration, done = s.Done, file = _podcasts.FileOf(s) != null, progress = _podcasts.DownloadProgress(s.Episode.Id),
    };

    private object Row(PodcastShow show, PodcastEpisode episode, EpisodeState? state) => new { show, episode, state = State(state) };

    private const int Page = 60;
    private (string Feed, List<PodcastEpisode> Episodes) _open = ("", new());

    private async Task<object> ShowAsync(PodcastShow show, int from)
    {
        if (from == 0 || _open.Feed != show.FeedUrl)
        {
            var episodes = await _podcasts.EpisodesAsync(show); // completes the show too: author, picture, description
            _open = (show.FeedUrl, episodes);
            _podcasts.MarkSeen(show);
        }
        var states = _podcasts.States();
        return new
        {
            show, followed = _podcasts.IsFollowed(show), count = _open.Episodes.Count,
            episodes = _open.Episodes.Skip(from).Take(Page).Select(e => new { episode = e, state = State(states.GetValueOrDefault(e.Id)) }),
        };
    }

    private object? Follow(PodcastShow show, bool on) { _podcasts.SetFollowed(show, on); return null; }

    private object? MarkDone(PodcastShow show, PodcastEpisode episode, bool on)
    {
        _podcasts.Remember(show, episode);
        _podcasts.SetDone(episode.Id, on);
        return null;
    }

    /// <summary>Downloads, cancels the download or deletes the file, by what the episode is at.</summary>
    private async Task<object?> DownloadAsync(PodcastShow show, PodcastEpisode episode)
    {
        if (_podcasts.DownloadProgress(episode.Id) != null) _podcasts.CancelDownload(episode.Id);
        else if (_podcasts.FileOf(_podcasts.Find(episode.Id)) != null) { if (!_podcasts.DeleteDownload(episode.Id)) throw new IOException(_texts["podcast.delete_failed"]); }
        else
            try { await _podcasts.DownloadAsync(show, episode); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException) { throw new IOException(_texts["podcast.download_failed"], ex); }
        return null;
    }

    // ===== From the PC =====

    /// <summary>Adds a file made by Shazim on the PC: its library (JSON) or its podcasts (OPML). Returns what to tell.</summary>
    public async Task<string> ImportAsync(string path)
    {
        using (var peek = new StreamReader(path))
        {
            int c;
            while ((c = peek.Read()) is ' ' or '\r' or '\n' or '\t' or 0xFEFF) { }
            if (c == '<')
            {
                peek.Close();
                int added = _podcasts.ImportOpml(await File.ReadAllTextAsync(path));
                _ = Task.Run(async () => { try { await _podcasts.CheckNewAsync(); } catch (Exception) { } }); // brings their pictures
                return string.Format(_texts["podcast.imported"], added);
            }
        }
        var r = await _library.ImportAsync(await LibraryService.ReadExportAsync(path));
        return string.Format(_texts["lib.imported"], r.TracksAdded, r.DetectionsAdded, r.FavoritesAdded);
    }

    /// <summary>What to tell the user of an error: the network's have their own text.</summary>
    public string Explain(Exception ex) => ex switch
    {
        PodcastWithoutFeedException => _texts["podcast.no_feed"],
        YouTubeLookupException { Problem: YouTubeProblem.BadKey } => _texts["player.bad_key"],
        YouTubeLookupException { Problem: YouTubeProblem.Quota } => _texts["player.quota"],
        YouTubeLookupException { Problem: YouTubeProblem.Busy } => _texts["phone.youtube_busy"],
        YouTubeLookupException => _texts["core.offline"],
        HttpRequestException { StatusCode: not null } => _texts["phone.no_answer"], // the site is at fault, not the connection
        HttpRequestException or OperationCanceledException or System.Net.Sockets.SocketException => _texts["core.offline"],
        IOException when ex.Message.Length > 0 => ex.Message,
        _ => _texts["phone.error"],
    };

    public string TextOf(string key) => _texts.GetValueOrDefault(key) ?? key;
    public void Raise(string name, object? data) => Event?.Invoke(name, data);
}
