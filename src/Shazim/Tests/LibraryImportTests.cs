using Shazim.Core.Models;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class LibraryImportTests
{
    [Fact]
    public async Task ExportThenImport_RestoresTracksListensAndFavourites()
    {
        var (source, _, _) = TestDb.Create();
        await source.AddTrackAsync(TestDb.Track("a", "Alpha", "One"));
        await source.AddTrackAsync(TestDb.Track("b", "Beta", "Two"));
        await source.RecordDetectionAsync("a", 1, "pc", isAuto: false, "pc");
        await source.RecordDetectionAsync("b", 1, "mic", isAuto: true, "mic");
        await source.SetFavoriteAsync("b", true);
        var file = Path.Combine(Path.GetTempPath(), $"shazim_export_{Guid.NewGuid():N}.json");
        await source.ExportAsync(file);

        var (target, _, _) = TestDb.Create();
        var result = await target.ImportAsync(await LibraryService.ReadExportAsync(file));

        Assert.Equal(new LibraryService.ImportResult(2, 2, 1), result);
        var all = await target.GetAllAsync();
        Assert.Equal(2, all.Count);
        Assert.True(all.Single(t => t.Id == "b").IsFavorite);
        Assert.Equal(1, all.Single(t => t.Id == "a").DetectionCount);
        Assert.Equal("mic", (await target.GetTrackHistoryAsync("b")).Single().SourceKind);
    }

    [Fact]
    public async Task ImportTwice_AddsNothingTheSecondTime()
    {
        var (source, _, _) = TestDb.Create();
        await source.AddTrackAsync(TestDb.Track("a"));
        await source.RecordDetectionAsync("a", 1, "pc", isAuto: false);
        var file = Path.Combine(Path.GetTempPath(), $"shazim_export_{Guid.NewGuid():N}.json");
        await source.ExportAsync(file);
        var archive = await LibraryService.ReadExportAsync(file);

        var (target, _, _) = TestDb.Create();
        await target.ImportAsync(archive);
        var again = await target.ImportAsync(archive);

        Assert.Equal(new LibraryService.ImportResult(0, 0, 0), again);
        Assert.Equal(1, await target.GetDetectionCountAsync());
    }

    [Fact]
    public async Task Import_KeepsTheLocalCopyOfAKnownTrack()
    {
        var (target, _, _) = TestDb.Create();
        await target.AddTrackAsync(TestDb.Track("a", "Local title"));
        var incoming = TestDb.Track("a", "Imported title");
        var archive = new LibraryService.LibraryArchive(new[] { incoming }, Array.Empty<Detection>(), new HashSet<string>());

        var result = await target.ImportAsync(archive);

        Assert.Equal(0, result.TracksAdded);
        Assert.Equal("Local title", (await target.GetTrackAsync("a"))!.Title);
    }

    [Fact]
    public async Task ReadExport_RefusesAFileThatIsNotAnExport()
    {
        var file = Path.Combine(Path.GetTempPath(), $"shazim_bad_{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, "{\"hello\":1}");
        await Assert.ThrowsAsync<InvalidDataException>(() => LibraryService.ReadExportAsync(file));
    }

    [Fact]
    public async Task Backup_WeeklyAndKeepsTheMostRecent()
    {
        var (lib, _, _) = TestDb.Create();
        await lib.AddTrackAsync(TestDb.Track("a"));
        var folder = Path.Combine(Path.GetTempPath(), $"shazim_backups_{Guid.NewGuid():N}");
        var day = new DateTime(2026, 1, 1);
        try
        {
            Assert.NotNull(await lib.BackupIfDueAsync(folder, TimeSpan.FromDays(7), keep: 2, now: day));
            Assert.Null(await lib.BackupIfDueAsync(folder, TimeSpan.FromDays(7), keep: 2, now: day.AddDays(3)));
            Assert.NotNull(await lib.BackupIfDueAsync(folder, TimeSpan.FromDays(7), keep: 2, now: day.AddDays(7)));
            Assert.NotNull(await lib.BackupIfDueAsync(folder, TimeSpan.FromDays(7), keep: 2, now: day.AddDays(14)));

            var names = Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "shazim-2026-01-08.db", "shazim-2026-01-15.db" }, names);

            // The copy is a working library.
            var copy = Data.Repositories.SqliteTrackRepository.ForFile(Path.Combine(folder, names[1]!));
            Assert.Single(await copy.GetAllTracksAsync());
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public async Task Import_MatchesTheSameSongUnderAnotherId()
    {
        var (target, _, _) = TestDb.Create();
        await target.AddTrackAsync(TestDb.Track("shazam:1", "Déjà vu", "Beyoncé"));
        var incoming = TestDb.Track("itunes:9", "Deja Vu", "beyonce");
        var archive = new LibraryService.LibraryArchive(new[] { incoming },
            new[] { new Detection { TrackId = "itunes:9", DetectedAt = new DateTime(2025, 5, 1, 10, 0, 0, DateTimeKind.Utc) } },
            new HashSet<string> { "itunes:9" });

        var result = await target.ImportAsync(archive);

        Assert.Equal(new LibraryService.ImportResult(0, 1, 1), result);
        var t = Assert.Single(await target.GetAllAsync());
        Assert.True(t.IsFavorite);
        Assert.Equal(1, t.DetectionCount);
    }

    [Fact]
    public async Task Backup_IgnoresOtherFilesAndFutureDates()
    {
        var (lib, _, _) = TestDb.Create();
        await lib.AddTrackAsync(TestDb.Track("a"));
        var folder = Path.Combine(Path.GetTempPath(), $"shazim_backups_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "shazim-my copy.db"), "x");
            File.WriteAllText(Path.Combine(folder, "shazim-2030-01-01.db"), "x"); // clock was once ahead
            var day = new DateTime(2026, 1, 1);
            Assert.NotNull(await lib.BackupIfDueAsync(folder, TimeSpan.FromDays(7), keep: 2, now: day));
            Assert.Null(await lib.BackupIfDueAsync(folder, TimeSpan.FromDays(7), keep: 2, now: day.AddDays(1)));
            Assert.True(File.Exists(Path.Combine(folder, "shazim-my copy.db")));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public async Task Backup_SkipsAnEmptyLibrary()
    {
        var (lib, _, _) = TestDb.Create();
        var folder = Path.Combine(Path.GetTempPath(), $"shazim_backups_{Guid.NewGuid():N}");
        Assert.Null(await lib.BackupIfDueAsync(folder, TimeSpan.FromDays(7), keep: 4));
    }
}
