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
/// Internet radios from Radio Browser: popular stations of the user's country or the world, search
/// by name or style, and the user's favourite stations (saved in the data folder). Only the words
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
    private readonly object _lock = new();
    private List<RadioStation>? _favorites;
    private string? _server;

    public RadioService(IAppHttpClientFactory http, ILogger<RadioService> logger)
        : this(http, logger, Path.Combine(AppPaths.DataDirectory, "radios.json")) { }

    public RadioService(IAppHttpClientFactory http, ILogger<RadioService> logger, string favoritesFile)
    {
        _http = http;
        _logger = logger;
        _favoritesFile = favoritesFile;
    }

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

    private async Task<List<RadioStation>> QueryAsync(string path, CancellationToken ct)
    {
        var json = await GetAsync(path, ct).ConfigureAwait(false);
        return Playable(JsonSerializer.Deserialize<List<RadioStation>>(json) ?? new());
    }

    /// <summary>Plain MP3/AAC streams only, working, one per name. Public for tests.</summary>
    public static List<RadioStation> Playable(IEnumerable<RadioStation> stations) => stations
        .Where(s => s.Hls == 0 && s.LastCheckOk == 1 && Uri.TryCreate(s.Url, UriKind.Absolute, out var u) &&
                    (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) &&
                    !u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) &&
                    !u.AbsolutePath.EndsWith(".pls", StringComparison.OrdinalIgnoreCase) &&
                    s.Codec.ToUpperInvariant() is "MP3" or "AAC" or "AAC+")
        .GroupBy(s => s.Name.Trim().ToLowerInvariant())
        .Select(g => g.OrderByDescending(s => s.Bitrate).First())
        .ToList();

    private async Task<string> GetAsync(string path, CancellationToken ct)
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
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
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
