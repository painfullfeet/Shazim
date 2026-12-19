using System.Text.Json;
using Shazim.Core.Logging;
using Shazim.Core.Models;
using Shazim.Core.Services;

namespace Shazim.Core.Catalog;

/// <summary>A recent album, EP or single by an artist of the library.</summary>
public sealed record NewRelease(string Artist, CatalogAlbum Album);

/// <summary>
/// "New from your artists": once a day, looks up on Deezer the latest releases of the artists the user
/// Shazams most, and keeps those out in the last <see cref="Window"/>. The answer and the releases already
/// announced are kept in <c>releases.json</c> in the data folder, so each release is announced once.
/// Only artist names and Deezer ids are sent.
/// </summary>
public sealed class NewReleasesService
{
    /// <summary>How far back a release still counts as new.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(45);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(20);
    private const int MaxArtists = 25;

    private readonly DeezerCatalogService _catalog;
    private readonly LibraryService _library;
    private readonly ILogger<NewReleasesService> _logger;
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private State? _state;

    public NewReleasesService(DeezerCatalogService catalog, LibraryService library, ILogger<NewReleasesService> logger)
        : this(catalog, library, logger, Path.Combine(AppPaths.DataDirectory, "releases.json")) { }

    public NewReleasesService(DeezerCatalogService catalog, LibraryService library, ILogger<NewReleasesService> logger, string file)
    {
        _catalog = catalog;
        _library = library;
        _logger = logger;
        _file = file;
    }

    /// <summary>Clock, replaceable by tests.</summary>
    internal Func<DateTime> Now { get; set; } = () => DateTime.Now;

    /// <summary>
    /// The new releases, newest first: the last answer when it is recent enough, otherwise a fresh check.
    /// Network errors are thrown only when nothing was ever fetched.
    /// </summary>
    public async Task<IReadOnlyList<NewRelease>> GetAsync(bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync().ConfigureAwait(false);
            if (!force && state.CheckedAt is { } at && Now() - at < CheckEvery) return Fresh(state.Releases);
            try
            {
                state.Releases = await FetchAsync(ct).ConfigureAwait(false);
                state.CheckedAt = Now();
                Save(state);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && state.CheckedAt != null)
            {
                _logger.LogInformation("New releases not refreshed: {Message}", ex.Message);
            }
            return Fresh(state.Releases);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Releases never announced before; they are marked as announced.</summary>
    public async Task<IReadOnlyList<NewRelease>> TakeUnannouncedAsync(IReadOnlyList<NewRelease> releases)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var state = await LoadAsync().ConfigureAwait(false);
            var fresh = releases.Where(r => !state.Announced.Contains(r.Album.Id)).ToList();
            if (fresh.Count == 0) return fresh;
            foreach (var r in fresh) state.Announced.Add(r.Album.Id);
            // Old ids are of no use once out of the window: keep the file small.
            if (state.Announced.Count > 500) state.Announced = state.Announced.Skip(state.Announced.Count - 300).ToHashSet();
            Save(state);
            return fresh;
        }
        finally { _gate.Release(); }
    }

    /// <summary>The artists to follow: most Shazamed and liked, recent ones weigh more.</summary>
    internal static List<string> PickArtists(IEnumerable<Track> library, DateTime nowUtc, int max = MaxArtists)
    {
        var weights = new Dictionary<string, (string Name, double W)>();
        foreach (var t in library)
        {
            var name = TrackExtrasService.MainArtist(t.Artist);
            if (name.Length == 0) continue;
            var key = DeezerCatalogService.Fold(name);
            if (key.Length == 0) continue;
            var last = t.LastDetectedAt ?? t.UpdatedAt;
            double recency = 1 / (1 + Math.Max(0, (nowUtc - last).TotalDays) / 60);
            double w = (1 + Math.Min(t.DetectionCount, 20)) * (t.IsFavorite ? 2 : 1) * (0.5 + recency);
            weights[key] = weights.TryGetValue(key, out var e) ? (e.Name, e.W + w) : (name, w);
        }
        return weights.Values.OrderByDescending(x => x.W).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                      .Take(max).Select(x => x.Name).ToList();
    }

    private IReadOnlyList<NewRelease> Fresh(List<NewRelease> all)
    {
        var since = Now().Date - Window;
        return all.Where(r => r.Album.Released is { } d && d >= since && d <= Now().Date.AddDays(1))
                  .OrderByDescending(r => r.Album.ReleaseDate, StringComparer.Ordinal).ToList();
    }

    private async Task<List<NewRelease>> FetchAsync(CancellationToken ct)
    {
        var artists = PickArtists(await _library.GetAllAsync().ConfigureAwait(false), DateTime.UtcNow);
        var found = new List<NewRelease>();
        int failures = 0;
        using var limit = new SemaphoreSlim(4);
        await Task.WhenAll(artists.Select(async name =>
        {
            await limit.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var artist = await _catalog.FindArtistAsync(name, ct).ConfigureAwait(false);
                if (artist == null) return;
                var albums = await _catalog.AlbumsAsync(artist.Id, 10, ct).ConfigureAwait(false);
                lock (found) found.AddRange(albums.Select(a => new NewRelease(artist.Name, a)));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref failures);
            }
            finally { limit.Release(); }
        })).ConfigureAwait(false);
        if (artists.Count > 0 && failures == artists.Count) throw new HttpRequestException("Deezer unreachable");

        var since = Now().Date - Window;
        // The same release can come from two artists (a duet): keep it once.
        return found.Where(r => r.Album.Released is { } d && d >= since)
                    .GroupBy(r => r.Album.Id).Select(g => g.First())
                    .OrderByDescending(r => r.Album.ReleaseDate, StringComparer.Ordinal).Take(60).ToList();
    }

    // ===== releases.json =====

    private sealed class State
    {
        public DateTime? CheckedAt { get; set; }
        public List<NewRelease> Releases { get; set; } = new();
        public HashSet<long> Announced { get; set; } = new();
    }

    private async Task<State> LoadAsync()
    {
        if (_state != null) return _state;
        try
        {
            if (File.Exists(_file))
                _state = JsonSerializer.Deserialize<State>(await File.ReadAllTextAsync(_file).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogInformation("releases.json unreadable, starting over: {Message}", ex.Message);
        }
        _state ??= new State();
        _state.Releases ??= new();
        _state.Announced ??= new();
        return _state;
    }

    private void Save(State state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("releases.json not saved: {Message}", ex.Message);
        }
    }
}
