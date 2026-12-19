using System.Globalization;
using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;

namespace Shazim.Core.Catalog;

/// <summary>An upcoming concert.</summary>
public sealed record Concert(string Artist, string Name, DateTime Date, bool HasTime, string Venue, string City, string CountryCode, string Url);

/// <summary>Ticketmaster refused the key (wrong, disabled or over its daily quota).</summary>
public sealed class ConcertKeyRejectedException : Exception
{
    public ConcertKeyRejectedException(string message) : base(message) { }
}

/// <summary>
/// Upcoming concerts from the Ticketmaster Discovery API, with the user's own free key (like the YouTube
/// key, it stays on the PC and is only sent to Ticketmaster). Only artist names and a country code are
/// sent; the city is compared on the PC. Answers are kept in memory for six hours.
/// </summary>
public sealed class ConcertService
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(6);
    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<ConcertService> _logger;
    private readonly Func<string> _key;
    private readonly Dictionary<string, (DateTime At, List<Concert> List)> _cache = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ConcertService(IAppHttpClientFactory http, ILogger<ConcertService> logger, Func<string> key)
    {
        _http = http;
        _logger = logger;
        _key = key;
    }

    /// <summary>Clock, replaceable by tests.</summary>
    internal Func<DateTime> Today { get; set; } = () => DateTime.Today;

    /// <summary>Pause between two requests (Ticketmaster allows 5 a second).</summary>
    internal TimeSpan Spacing { get; set; } = TimeSpan.FromMilliseconds(250);

    public bool HasKey => IsPlausibleKey(_key());

    public static bool IsPlausibleKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Trim().Length is >= 16 and <= 64 && key.Trim().All(char.IsAsciiLetterOrDigit);

    /// <summary>The artist's upcoming concerts (worldwide, or in one country), soonest first.</summary>
    public async Task<List<Concert>> ForArtistAsync(string artist, string? country = null, CancellationToken ct = default)
    {
        artist = Services.TrackExtrasService.MainArtist(artist ?? "");
        if (artist.Length == 0 || !HasKey) return new();
        country = NormalizeCountry(country);
        var cacheKey = DeezerCatalogService.Fold(artist) + "|" + country;
        lock (_cache)
            if (_cache.TryGetValue(cacheKey, out var hit) && DateTime.UtcNow - hit.At < KeepFor) return hit.List.ToList();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var url = "https://app.ticketmaster.com/discovery/v2/events.json?classificationName=music&sort=date,asc&size=50" +
                      "&keyword=" + Uri.EscapeDataString(artist.Length > 100 ? artist[..100] : artist) +
                      (country.Length == 2 ? "&countryCode=" + country : "") +
                      "&apikey=" + Uri.EscapeDataString(_key().Trim());
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var r = await _http.CreateClient().GetAsync(url, timeout.Token).ConfigureAwait(false);
            if ((int)r.StatusCode is 401 or 403 or 429) throw new ConcertKeyRejectedException($"Ticketmaster: {(int)r.StatusCode}");
            r.EnsureSuccessStatusCode();
            var list = Parse(await r.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false), artist, Today());
            lock (_cache)
            {
                if (_cache.Count > 200) _cache.Clear();
                _cache[cacheKey] = (DateTime.UtcNow, list);
            }
            await Task.Delay(Spacing, ct).ConfigureAwait(false);
            return list.ToList();
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Concerts of these artists near the user: in the city when one is given, else anywhere in the country.
    /// Artists that fail are skipped; a rejected key is thrown.
    /// </summary>
    public async Task<List<Concert>> NearAsync(IEnumerable<string> artists, string city, string country, CancellationToken ct = default)
    {
        var all = new List<Concert>();
        int failures = 0, asked = 0;
        foreach (var artist in artists)
        {
            ct.ThrowIfCancellationRequested();
            asked++;
            try { all.AddRange((await ForArtistAsync(artist, country, ct).ConfigureAwait(false)).Where(c => IsNear(c, city, country))); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                failures++;
                _logger.LogInformation("Concerts of an artist unavailable: {Message}", ex.Message);
            }
        }
        if (asked > 0 && failures == asked) throw new HttpRequestException("Ticketmaster unreachable");
        return all.GroupBy(c => c.Url.Length > 0 ? c.Url : c.Artist + c.Date.ToString("O") + c.Venue).Select(g => g.First())
                  .OrderBy(c => c.Date).ToList();
    }

    /// <summary>Same city (accents, case and "Saint-"/"St" spelling ignored), or same country when no city is set.</summary>
    public static bool IsNear(Concert c, string? city, string? country)
    {
        country = NormalizeCountry(country);
        if (country.Length == 2 && c.CountryCode.Length == 2 && !c.CountryCode.Equals(country, StringComparison.OrdinalIgnoreCase)) return false;
        var wanted = CityKey(city);
        return wanted.Length == 0 || CityKey(c.City) == wanted;
    }

    private static string CityKey(string? city)
    {
        var k = DeezerCatalogService.Fold(city);
        return k.StartsWith("saint", StringComparison.Ordinal) ? "st" + k[5..] : k;
    }

    private static string NormalizeCountry(string? country)
    {
        country = (country ?? "").Trim().ToUpperInvariant();
        return country.Length == 2 && country.All(char.IsAsciiLetter) ? country : "";
    }

    /// <summary>Reads a Discovery API answer: only the artist's own concerts, from today on, https links only.</summary>
    internal static List<Concert> Parse(string json, string artist, DateTime today)
    {
        var list = new List<Concert>();
        if (string.IsNullOrWhiteSpace(json) || json.Length > 5_000_000) return list;
        var wanted = DeezerCatalogService.Fold(artist);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("_embedded", out var emb) || emb.ValueKind != JsonValueKind.Object ||
                !emb.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in events.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var name = Str(e, "name");
                string venue = "", city = "", countryCode = "";
                var performers = new List<string>();
                if (e.TryGetProperty("_embedded", out var inner) && inner.ValueKind == JsonValueKind.Object)
                {
                    if (inner.TryGetProperty("venues", out var venues) && venues.ValueKind == JsonValueKind.Array && venues.GetArrayLength() > 0 &&
                        venues[0] is { ValueKind: JsonValueKind.Object } v)
                    {
                        venue = Str(v, "name");
                        city = v.TryGetProperty("city", out var c) && c.ValueKind == JsonValueKind.Object ? Str(c, "name") : "";
                        countryCode = v.TryGetProperty("country", out var k) && k.ValueKind == JsonValueKind.Object ? Str(k, "countryCode") : "";
                    }
                    if (inner.TryGetProperty("attractions", out var acts) && acts.ValueKind == JsonValueKind.Array)
                        performers.AddRange(acts.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object).Select(a => DeezerCatalogService.Fold(Str(a, "name"))));
                }
                // The keyword search also finds tributes and festivals that merely mention the name.
                bool own = performers.Count > 0 ? performers.Contains(wanted) : DeezerCatalogService.Fold(name).Contains(wanted);
                if (!own || wanted.Length == 0) continue;

                if (!e.TryGetProperty("dates", out var dates) || !dates.TryGetProperty("start", out var start) || start.ValueKind != JsonValueKind.Object) continue;
                if (!DateTime.TryParseExact(Str(start, "localDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
                if (day < today.Date) continue;
                bool hasTime = TimeSpan.TryParseExact(Str(start, "localTime"), @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var time);
                var url = Recognition.ShazamRecognitionService.HttpsOnly(Str(e, "url"));
                list.Add(new Concert(artist, name, hasTime ? day + time : day, hasTime, venue, city, countryCode.ToUpperInvariant(), url));
            }
        }
        catch (JsonException) { }
        return list.OrderBy(c => c.Date).ToList();
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";
}
