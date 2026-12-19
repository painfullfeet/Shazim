using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Radio;

/// <summary>An internet radio station from Radio Browser (radio-browser.info, free and open).</summary>
public sealed class RadioStation
{
    [JsonPropertyName("stationuuid")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("url_resolved")] public string Url { get; set; } = "";
    [JsonPropertyName("favicon")] public string Favicon { get; set; } = "";
    [JsonPropertyName("country")] public string Country { get; set; } = "";
    [JsonPropertyName("countrycode")] public string CountryCode { get; set; } = "";
    [JsonPropertyName("tags")] public string Tags { get; set; } = "";
    [JsonPropertyName("codec")] public string Codec { get; set; } = "";
    [JsonPropertyName("bitrate")] public int Bitrate { get; set; }
    [JsonPropertyName("hls")] public int Hls { get; set; }
    [JsonPropertyName("lastcheckok")] public int LastCheckOk { get; set; } = 1;
    [JsonPropertyName("clickcount")] public int ClickCount { get; set; }
    [JsonPropertyName("state")] public string State { get; set; } = "";
    [JsonPropertyName("geo_lat")] public double? Lat { get; set; }
    [JsonPropertyName("geo_long")] public double? Lon { get; set; }

    /// <summary>True when the station has a real position (not missing, not "0, 0", in range).</summary>
    [JsonIgnore]
    public bool HasPosition => Lat is { } la && Lon is { } lo && double.IsFinite(la) && double.IsFinite(lo) &&
                               Math.Abs(la) <= 90 && Math.Abs(lo) <= 180 && (Math.Abs(la) > 0.001 || Math.Abs(lo) > 0.001);

    /// <summary>"Pop · Dance · 128 kbps MP3"</summary>
    [JsonIgnore]
    public string Detail
    {
        get
        {
            var tags = Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => t.Length is > 1 and < 20).Take(2)
                .Select(t => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(t));
            var parts = new List<string>(tags);
            if (Bitrate > 0) parts.Add($"{Bitrate} kbps {Codec}".Trim());
            else if (Codec.Length > 0) parts.Add(Codec);
            return string.Join(" · ", parts);
        }
    }

    /// <summary>True when a tag names the style ("hiphop" also finds "Hip-Hop" and "hip hop").</summary>
    public bool HasStyle(string style) =>
        (Tags ?? "").Replace(" ", "").Replace("-", "").Contains(style, StringComparison.OrdinalIgnoreCase);

    /// <summary>The station as a "track" for the player bar (no audio file, a live stream).</summary>
    public Track ToTrack() => new()
    {
        Id = RadioService.TrackPrefix + Id,
        Title = Name.Trim(),
        Artist = Country.Length > 0 ? Country : "Radio",
        AlbumArtUrl = Favicon.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? Favicon : "",
        Source = "radio",
    };
}

/// <summary>
/// Internet radios from Radio Browser: popular stations of a country or the world, search by name or
/// style, the stations of the whole world that have a position (for the globe, cached a few days in
/// the data folder) and the user's favourite stations (saved in the data folder). Only the words
/// searched, a country code or a style are sent; a "click" is reported when a station is played,
/// as the service asks. Only plain MP3/AAC streams are kept (Windows plays them directly).
/// </summary>
public sealed class RadioService
{
    public const string TrackPrefix = "radio:";
    private const string UserAgent = "Shazim/3.0 (https://github.com/painfullfeet/Shazim)";
    private static readonly string[] Fallbacks = { "de1.api.radio-browser.info", "de2.api.radio-browser.info", "fi1.api.radio-browser.info" };
    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<RadioService> _logger;
    private readonly string _favoritesFile;
    private readonly string _globeFile;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _globeGate = new(1, 1);
    private List<RadioStation>? _globe;
    private List<RadioStation>? _favorites;
    private string? _server;

    public RadioService(IAppHttpClientFactory http, ILogger<RadioService> logger)
        : this(http, logger, Path.Combine(AppPaths.DataDirectory, "radios.json")) { }

    public RadioService(IAppHttpClientFactory http, ILogger<RadioService> logger, string favoritesFile)
    {
        _http = http;
        _logger = logger;
        _favoritesFile = favoritesFile;
        _globeFile = Path.Combine(Path.GetDirectoryName(favoritesFile) ?? "", "radio-globe.json");
    }

    /// <summary>Stations per page and most pages read for the globe (the most played first).</summary>
    public const int GlobePageSize = 10000, GlobeMaxPages = 4;

    /// <summary>How long the globe's stations are reused before they are asked again.</summary>
    public static readonly TimeSpan GlobeCacheAge = TimeSpan.FromDays(3);

    public event EventHandler? FavoritesChanged;

    public static bool IsRadio(Track? t) => t?.Id.StartsWith(TrackPrefix, StringComparison.Ordinal) == true;

    // ===== Catalogue =====

    /// <summary>Most played stations of a country ("FR"), or of the world when null.</summary>
    public Task<List<RadioStation>> TopAsync(string? countryCode, CancellationToken ct = default) =>
        QueryAsync(countryCode is { Length: 2 }
            ? $"json/stations/search?countrycode={Uri.EscapeDataString(countryCode)}&order=clickcount&reverse=true&hidebroken=true&limit=80"
            : "json/stations/search?order=clickcount&reverse=true&hidebroken=true&limit=80", ct);

    /// <summary>Stations by name, or by style when <paramref name="byTag"/>.</summary>
    public Task<List<RadioStation>> SearchAsync(string text, bool byTag, CancellationToken ct = default)
    {
        text = text.Trim();
        if (text.Length < 2) return Task.FromResult(new List<RadioStation>());
        var field = byTag ? "tag" : "name";
        return QueryAsync($"json/stations/search?{field}={Uri.EscapeDataString(text)}&order=clickcount&reverse=true&hidebroken=true&limit=80", ct);
    }

    /// <summary>Tells Radio Browser a station was played (their popularity ranking). Best effort.</summary>
    public async Task ReportClickAsync(RadioStation station)
    {
        try { await GetAsync($"json/url/{Uri.EscapeDataString(station.Id)}", CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
    }

    /// <summary>Countries that have stations, one per code, the most stations first.</summary>
    public async Task<List<RadioCountry>> CountriesAsync(CancellationToken ct = default)
    {
        var json = await GetAsync("json/countries", ct).ConfigureAwait(false);
        return RadioCountry.Merge(JsonSerializer.Deserialize<List<RadioCountry>>(json) ?? new());
    }

    /// <summary>
    /// Every playable station that has a position, for the globe: read from the cache when it is
    /// recent, else asked page by page (the most played first) and saved. When the service does not
    /// answer, an older cache is used. <paramref name="progress"/> gets the stations read so far.
    /// </summary>
    public async Task<List<RadioStation>> GlobeAsync(IProgress<int>? progress = null, CancellationToken ct = default)
    {
        await _globeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_globe != null) return _globe;
            // The cache is big (tens of thousands of stations): read it off the UI thread.
            var (cached, age) = await Task.Run(ReadGlobeCache, ct).ConfigureAwait(false);
            if (cached != null && age < GlobeCacheAge) return _globe = cached;
            var all = new List<RadioStation>();
            try
            {
                for (int page = 0; page < GlobeMaxPages; page++)
                {
                    var json = await GetAsync("json/stations/search?has_geo_info=true&hidebroken=true&order=clickcount&reverse=true" +
                                              $"&limit={GlobePageSize}&offset={page * GlobePageSize}", ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
                    var batch = JsonSerializer.Deserialize<List<RadioStation>>(json) ?? new();
                    all.AddRange(batch);
                    progress?.Report(all.Count);
                    if (batch.Count < GlobePageSize) break;
                }
                var list = Playable(all.Where(s => s.HasPosition), perCountry: true);
                WriteGlobeCache(list);
                return _globe = list;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException && (cached != null || all.Count > 0))
            {
                // Service down: an older cache, else the pages already received (not saved, so
                // the next session tries again).
                if (cached != null) return _globe = cached;
                return Playable(all.Where(s => s.HasPosition), perCountry: true);
            }
        }
        finally { _globeGate.Release(); }
    }

    private (List<RadioStation>? List, TimeSpan Age) ReadGlobeCache()
    {
        try
        {
            if (!File.Exists(_globeFile)) return (null, TimeSpan.MaxValue);
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(_globeFile);
            var list = JsonSerializer.Deserialize<List<RadioStation>>(File.ReadAllText(_globeFile));
            return (list is { Count: > 0 } ? list : null, age);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return (null, TimeSpan.MaxValue); }
    }

    private void WriteGlobeCache(List<RadioStation> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_globeFile)!);
            var tmp = _globeFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list));
            File.Move(tmp, _globeFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task<List<RadioStation>> QueryAsync(string path, CancellationToken ct)
    {
        var json = await GetAsync(path, ct).ConfigureAwait(false);
        return Playable(JsonSerializer.Deserialize<List<RadioStation>>(json) ?? new());
    }

    /// <summary>
    /// Plain MP3/AAC streams only, working, one per name (one per name and country when
    /// <paramref name="perCountry"/>: many countries have their own "Radio 1"). Public for tests.
    /// </summary>
    public static List<RadioStation> Playable(IEnumerable<RadioStation> stations, bool perCountry = false) => stations
        .Where(s => s.Hls == 0 && s.LastCheckOk == 1 && Uri.TryCreate(s.Url, UriKind.Absolute, out var u) &&
                    (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) &&
                    !u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) &&
                    !u.AbsolutePath.EndsWith(".pls", StringComparison.OrdinalIgnoreCase) &&
                    s.Codec.ToUpperInvariant() is "MP3" or "AAC" or "AAC+")
        .GroupBy(s => perCountry ? (s.CountryCode ?? "").ToUpperInvariant() + "|" + (s.Name ?? "").Trim().ToLowerInvariant() : (s.Name ?? "").Trim().ToLowerInvariant())
        .Select(g => g.OrderByDescending(s => s.Bitrate).First())
        .ToList();

    private async Task<string> GetAsync(string path, CancellationToken ct, TimeSpan? timeoutAfter = null)
    {
        var client = _http.CreateClient();
        var servers = new List<string>();
        if (_server != null) servers.Add(_server);
        servers.AddRange(Fallbacks.Where(f => f != _server));
        HttpRequestException? last = null;
        foreach (var server in servers)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://{server}/{path}");
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(timeoutAfter ?? TimeSpan.FromSeconds(10));
                using var resp = await client.SendAsync(req, timeout.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                _server = server;
                return await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) { last = ex; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { last = new HttpRequestException("timeout"); }
        }
        _logger.LogInformation("Radio Browser unavailable: {Message}", last?.Message);
        throw last ?? new HttpRequestException("Radio Browser unavailable");
    }

    // ===== Favourites =====

    public IReadOnlyList<RadioStation> Favorites() { lock (_lock) { LoadFavorites(); return _favorites!.ToList(); } }

    public bool IsFavorite(string id) { lock (_lock) { LoadFavorites(); return _favorites!.Any(s => s.Id == id); } }

    public void SetFavorite(RadioStation station, bool favorite)
    {
        lock (_lock)
        {
            LoadFavorites();
            _favorites!.RemoveAll(s => s.Id == station.Id);
            if (favorite) _favorites.Insert(0, station);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_favoritesFile)!);
                var tmp = _favoritesFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_favorites));
                File.Move(tmp, _favoritesFile, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        FavoritesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadFavorites()
    {
        if (_favorites != null) return;
        try { _favorites = File.Exists(_favoritesFile) ? JsonSerializer.Deserialize<List<RadioStation>>(File.ReadAllText(_favoritesFile)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _favorites = new(); }
    }
}
