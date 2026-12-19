using Xunit;

namespace Shazim.Tests;

/// <summary>The library keeps its list in memory between changes; every change must still show at once.</summary>
public class LibrarySnapshotTests
{
    [Fact]
    public async Task Search_SeesEveryKindOfChange()
    {
        var (lib, _, _) = TestDb.Create();
        await lib.AddTrackAsync(TestDb.Track("1", "Déjà vu", "Beyoncé"));
        Assert.Single(await lib.SearchAsync("deja"));

        await lib.AddTrackAsync(TestDb.Track("2", "Deja Again", "Other"));
        Assert.Equal(2, (await lib.SearchAsync("deja")).Count);

        await lib.SetFavoriteAsync("2", true);
        Assert.True((await lib.SearchAsync("again")).Single().IsFavorite);

        await lib.RecordDetectionAsync("1", 1, "pc", isAuto: false);
        Assert.Equal(1, (await lib.SearchAsync("beyonce")).Single().DetectionCount);

        await lib.DeleteTrackAsync("1");
        Assert.Empty(await lib.SearchAsync("beyonce"));
    }

    [Fact]
    public async Task ChangingAReturnedTrack_DoesNotChangeTheLibrary()
    {
        var (lib, _, _) = TestDb.Create();
        await lib.AddTrackAsync(TestDb.Track("1", "Song"));
        var first = (await lib.GetAllAsync()).Single();
        first.Title = "Changed by a caller";
        first.IsFavorite = true;

        var again = (await lib.SearchAsync("")).Single();
        Assert.Equal("Song", again.Title);
        Assert.False(again.IsFavorite);
        Assert.NotSame(first, again);
    }

    [Fact]
    public async Task Search_DoesNotMatchAcrossFields()
    {
        var (lib, _, _) = TestDb.Create();
        await lib.AddTrackAsync(TestDb.Track("1", "Night", "Owl"));
        Assert.Empty(await lib.SearchAsync("nightowl"));
        Assert.Single(await lib.SearchAsync(" night "));
    }

    [Fact]
    public async Task FindSame_MatchesArtistAndTitleWithoutAccents()
    {
        var (lib, _, _) = TestDb.Create();
        await lib.AddTrackAsync(TestDb.Track("lib", "Déjà vu", "Beyoncé"));

        var found = await lib.FindSameAsync(TestDb.Track("search-result", "DEJA VU", "beyonce"));
        Assert.Equal("lib", found!.Id);
        Assert.Null(await lib.FindSameAsync(TestDb.Track("x", "Deja", "Beyonce"))); // whole title only
    }
}
