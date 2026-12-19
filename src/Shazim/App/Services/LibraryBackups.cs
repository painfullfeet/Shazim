using System.IO;
using Shazim.Core;
using Shazim.Core.Models;
using Shazim.Core.Services;
using Shazim.Data.Repositories;

namespace Shazim.App.Services;

/// <summary>
/// Automatic copies of the library (backups\shazim-yyyy-MM-dd.db, one a week, the last 4 kept) and reading
/// a library to import: a full JSON export or one of these backups.
/// </summary>
public static class LibraryBackups
{
    public static string Folder => Path.Combine(AppPaths.DataDirectory, "backups");
    public static readonly TimeSpan Every = TimeSpan.FromDays(7);
    public const int Keep = 4;

    public static Task<string?> RunIfDueAsync(LibraryService library) => library.BackupIfDueAsync(Folder, Every, Keep);

    /// <summary>Reads a .json export or a .db backup; the backup is read from a temporary copy, never changed.</summary>
    public static async Task<LibraryService.LibraryArchive> ReadAsync(string path)
    {
        if (!path.EndsWith(".db", StringComparison.OrdinalIgnoreCase)) return await LibraryService.ReadExportAsync(path);

        var copy = Path.Combine(Path.GetTempPath(), $"shazim-import-{Guid.NewGuid():N}.db");
        File.Copy(path, copy);
        // A live library (not one of our backups) may keep recent changes in its -wal file: bring it along.
        if (File.Exists(path + "-wal")) File.Copy(path + "-wal", copy + "-wal");
        try
        {
            // No pooling: the copy must be closed (and deletable) as soon as it has been read.
            var repo = new SqliteTrackRepository($"Data Source={copy};Pooling=False");
            List<Track> tracks = await repo.GetAllTracksAsync();
            List<Detection> detections = await repo.GetAllDetectionsAsync();
            var favorites = tracks.Where(t => t.IsFavorite).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            return new LibraryService.LibraryArchive(tracks, detections, favorites);
        }
        finally
        {
            foreach (var f in new[] { copy, copy + "-wal", copy + "-shm" })
                try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
