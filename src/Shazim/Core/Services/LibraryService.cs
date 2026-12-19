using System.Text;
using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Services;

public enum LibrarySort { Recent, Artist, Title, MostPlayed }

/// <summary>
/// The local music library: tracks, detections history, favorites, export.
/// Works fully offline once tracks are identified.
/// </summary>
public class LibraryService
{
    private readonly ITrackRepository _repository;
    private readonly ILogger<LibraryService> _logger;

    public LibraryService(ITrackRepository repository, ILogger<LibraryService> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    /// <summary>Raised after any change (add, delete, favorite, clear).</summary>
    public event EventHandler? Changed;

    private void OnChanged()
    {
        Interlocked.Increment(ref _version); // the in-memory list is out of date
        _snapshot = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ===== In-memory list =====

    /// <summary>
    /// The library as last read, with each track's folded "title / artist / album" for search. Kept until the next
    /// change, so typing in the search box or opening a page does not read the whole database again.
    /// Every write goes through this service and calls <see cref="OnChanged"/>.
    /// </summary>
    private sealed record Snapshot(int Version, List<Track> Tracks, string[] SearchKeys);

    private volatile Snapshot? _snapshot;
    private const char Sep = '\u0000'; // cannot appear in a folded title, artist or album (Fold drops it)
    private int _version;

    private async Task<Snapshot> GetSnapshotAsync()
    {
        if (_snapshot is { } s && s.Version == Volatile.Read(ref _version)) return s;
        int version = Volatile.Read(ref _version);
        var tracks = await _repository.GetAllTracksAsync().ConfigureAwait(false);
        var keys = tracks.Select(t => Fold(t.Title) + Sep + Fold(t.Artist) + Sep + Fold(t.Album)).ToArray();
        var fresh = new Snapshot(version, tracks, keys);
        if (version == Volatile.Read(ref _version)) _snapshot = fresh; // a change during the read: do not keep it
        return fresh;
    }

    public async Task<string> AddTrackAsync(Track track)
    {
        var id = await _repository.UpsertTrackAsync(track).ConfigureAwait(false);
        _logger.LogInformation("Track saved: {Artist} - {Title}", track.Artist, track.Title);
        OnChanged();
        return id;
    }

    public Task<Track?> GetTrackAsync(string id) => _repository.GetTrackByIdAsync(id);

    public async Task<int> RecordDetectionAsync(string trackId, float confidence, string audioDevice, bool isAuto, string sourceKind = "")
    {
        var id = await _repository.AddDetectionAsync(new Detection
        {
            TrackId = trackId,
            Confidence = confidence,
            AudioDevice = audioDevice,
            IsAuto = isAuto,
            SourceKind = sourceKind,
            DetectedAt = DateTime.UtcNow
        }).ConfigureAwait(false);
        OnChanged();
        return id;
    }

    /// <summary>All tracks, most recently detected first. Copies: callers may change them freely.</summary>
    public async Task<List<Track>> GetAllAsync() =>
        (await GetSnapshotAsync().ConfigureAwait(false)).Tracks.Select(t => t.Clone()).ToList();

    /// <summary>Searches title, artist and album (accent and case insensitive), then sorts.</summary>
    public async Task<List<Track>> SearchAsync(string? query, LibrarySort sort = LibrarySort.Recent)
    {
        var snapshot = await GetSnapshotAsync().ConfigureAwait(false);
        IEnumerable<Track> result = snapshot.Tracks;

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = Fold(query.Trim());
            result = snapshot.Tracks.Where((_, i) => snapshot.SearchKeys[i].Contains(q, StringComparison.Ordinal));
        }

        result = sort switch
        {
            LibrarySort.Artist => result.OrderBy(t => t.Artist, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase),
            LibrarySort.Title => result.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Artist, StringComparer.CurrentCultureIgnoreCase),
            LibrarySort.MostPlayed => result.OrderByDescending(t => t.DetectionCount).ThenByDescending(t => t.LastDetectedAt),
            _ => result
        };
        return result.Select(t => t.Clone()).ToList();
    }

    private static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var normalized = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
            if (c != Sep && System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    public Task<List<Detection>> GetHistoryAsync(int count = 500) => _repository.GetRecentDetectionsAsync(count);

    /// <summary>Every time a track was identified, newest first.</summary>
    public Task<List<Detection>> GetTrackHistoryAsync(string trackId) => _repository.GetDetectionsForTrackAsync(trackId);

    public async Task ClearHistoryAsync()
    {
        await _repository.ClearDetectionsAsync().ConfigureAwait(false);
        OnChanged();
    }

    public Task<List<Track>> GetFavoritesAsync() => _repository.GetFavoritesAsync();

    /// <summary>Toggles the favorite flag and returns the new state.</summary>
    public async Task<bool> ToggleFavoriteAsync(string trackId)
    {
        bool newState = !await _repository.IsFavoriteAsync(trackId).ConfigureAwait(false);
        await _repository.SetFavoriteAsync(trackId, newState).ConfigureAwait(false);
        OnChanged();
        return newState;
    }

    public async Task SetFavoriteAsync(string trackId, bool favorite)
    {
        await _repository.SetFavoriteAsync(trackId, favorite).ConfigureAwait(false);
        OnChanged();
    }

    /// <summary>The library's copy of a track: same id, or same artist and title (a search result already Shazimed).</summary>
    public async Task<Track?> FindSameAsync(Track track)
    {
        if (await _repository.GetTrackByIdAsync(track.Id).ConfigureAwait(false) is { } byId) return byId;
        string a = Fold(track.Artist), t = Fold(track.Title);
        if (a.Length == 0 || t.Length == 0) return null;
        // The search keys already hold the folded title and artist: no database read, no folding per track.
        var snapshot = await GetSnapshotAsync().ConfigureAwait(false);
        var prefix = t + Sep + a + Sep;
        int i = Array.FindIndex(snapshot.SearchKeys, k => k.StartsWith(prefix, StringComparison.Ordinal));
        return i < 0 ? null : snapshot.Tracks[i].Clone();
    }

    /// <summary>
    /// Likes or unlikes a track from anywhere (search, player). Liking a track that is not in the
    /// library adds it, as a favourite. Returns the library's copy (or the track itself when unliked and absent).
    /// </summary>
    public async Task<Track> LikeAsync(Track track, bool like)
    {
        var existing = await FindSameAsync(track).ConfigureAwait(false);
        if (existing == null && !like) { track.IsFavorite = false; return track; }
        try
        {
            if (existing == null)
            {
                await _repository.UpsertTrackAsync(track).ConfigureAwait(false);
                existing = track;
                _logger.LogInformation("Track liked from search: {Artist} - {Title}", track.Artist, track.Title);
            }
            await _repository.SetFavoriteAsync(existing.Id, like).ConfigureAwait(false);
            existing.IsFavorite = like;
            return existing;
        }
        finally { OnChanged(); } // even after a failure half-way: the track may already be saved

    }

    public async Task DeleteTrackAsync(string trackId)
    {
        await _repository.DeleteTrackAsync(trackId).ConfigureAwait(false);
        _logger.LogInformation("Track deleted: {TrackId}", trackId);
        OnChanged();
    }

    /// <summary>Numbers for the statistics page (<paramref name="now"/> is local time).</summary>
    public async Task<LibraryStats> GetStatsAsync(DateTime now)
    {
        var detections = await _repository.GetAllDetectionsAsync().ConfigureAwait(false);
        var tracks = await GetAllAsync().ConfigureAwait(false);
        return LibraryStats.Compute(detections, tracks, now);
    }

    public Task<int> GetTrackCountAsync() => _repository.GetTrackCountAsync();
    public Task<int> GetDetectionCountAsync() => _repository.GetDetectionCountAsync();

    /// <summary>Exports the library to JSON, or to CSV when the path ends with .csv.</summary>
    public async Task<string> ExportAsync(string outputPath)
    {
        var tracks = await _repository.GetAllTracksAsync().ConfigureAwait(false);

        if (outputPath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            var sb = new StringBuilder();
            sb.AppendLine(CoreText.L("core.csv_header", "Titre;Artiste;Album;Année;Genre;Favori;Détections;Lien"));
            foreach (var t in tracks)
            {
                string Cell(string v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
                sb.AppendLine(string.Join(";", Cell(t.Title), Cell(t.Artist), Cell(t.Album), Cell(t.ReleaseYear), Cell(t.Genre),
                    t.IsFavorite ? CoreText.L("core.yes", "oui") : CoreText.L("core.no", "non"), t.DetectionCount.ToString(), Cell(t.FindLink("Shazam") ?? t.FindLink("Spotify") ?? "")));
            }
            await File.WriteAllTextAsync(outputPath, sb.ToString(), new UTF8Encoding(true)).ConfigureAwait(false);
        }
        else
        {
            var detections = await _repository.GetAllDetectionsAsync().ConfigureAwait(false);
            var export = new
            {
                exportDate = DateTime.UtcNow.ToString("O"),
                tracks,
                detections,
                favoriteTrackIds = tracks.Where(t => t.IsFavorite).Select(t => t.Id).ToList()
            };
            var json = JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(outputPath, json).ConfigureAwait(false);
        }

        _logger.LogInformation("Library exported to {Path}", outputPath);
        return outputPath;
    }
}
