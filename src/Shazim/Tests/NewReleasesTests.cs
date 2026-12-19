using System.Net;
using Shazim.Core.Catalog;
using Shazim.Core.Models;
using Shazim.Core.Services;
using Shazim.Data.Repositories;
using Xunit;

namespace Shazim.Tests;

public class NewReleasesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shazim-releases-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Today = new(2026, 12, 19, 10, 0, 0);

    public NewReleasesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void PickArtists_MostShazamedAndLikedFirst_MainArtistOnce()
    {
        var now = DateTime.UtcNow;
        var library = new[]
        {
            new Track { Artist = "Stromae", DetectionCount = 2, LastDetectedAt = now },
            new Track { Artist = "Stromae feat. Pomme", DetectionCount = 3, LastDetectedAt = now },
            new Track { Artist = "Angèle", DetectionCount = 1, IsFavorite = true, LastDetectedAt = now },
            new Track { Artist = "Old Band", DetectionCount = 1, LastDetectedAt = now.AddYears(-3) },
            new Track { Artist = "" },
        };
        var picked = NewReleasesService.PickArtists(library, now);
        Assert.Equal(new[] { "Stromae", "Angèle", "Old Band" }, picked);
        Assert.Equal(new[] { "Stromae" }, NewReleasesService.PickArtists(library, now, max: 1));
    }

    private (NewReleasesService Service, FakeHandler Handler) Make(Func<HttpRequestMessage, (HttpStatusCode, string)>? respond = null)
    {
        var lib = new LibraryService(SqliteTrackRepository.ForFile(Path.Combine(_dir, "lib.db")), new NullLogger<LibraryService>());
        lib.AddTrackAsync(new Track { Id = "t1", Title = "Santé", Artist = "Stromae" }).GetAwaiter().GetResult();
        var handler = new FakeHandler(respond ?? (r => r.RequestUri!.AbsolutePath switch
        {
            "/search/artist" => (HttpStatusCode.OK, """{"data":[{"id":5,"name":"Stromae"}]}"""),
            "/artist/5/albums" => (HttpStatusCode.OK, """
                {"data":[
                  {"id":100,"title":"Brand New","release_date":"2026-12-12","record_type":"single"},
                  {"id":101,"title":"Last Month","release_date":"2026-11-20","record_type":"album"},
                  {"id":102,"title":"Multitude","release_date":"2022-03-04","record_type":"album"}
                ]}
                """),
            _ => (HttpStatusCode.NotFound, "")
        }));
        var catalog = new DeezerCatalogService(new FakeHttpFactory(handler), new NullLogger<DeezerCatalogService>());
        var service = new NewReleasesService(catalog, lib, new NullLogger<NewReleasesService>(), Path.Combine(_dir, "releases.json"))
        {
            Now = () => Today
        };
        return (service, handler);
    }

    [Fact]
    public async Task Get_KeepsOnlyRecentReleases_NewestFirst()
    {
        var (service, _) = Make();
        var releases = await service.GetAsync();
        Assert.Equal(new[] { "Brand New", "Last Month" }, releases.Select(r => r.Album.Title));
        Assert.All(releases, r => Assert.Equal("Stromae", r.Artist));
    }

    [Fact]
    public async Task Get_AsksDeezerOnceADay_AndRemembersAcrossRuns()
    {
        var (service, handler) = Make();
        await service.GetAsync();
        int calls = handler.Requests.Count;
        await service.GetAsync();
        Assert.Equal(calls, handler.Requests.Count);

        var (again, handler2) = Make();
        Assert.Equal(2, (await again.GetAsync()).Count);
        Assert.Empty(handler2.Requests); // read from releases.json
    }

    [Fact]
    public async Task Unannounced_AreGivenOnce()
    {
        var (service, _) = Make();
        var releases = await service.GetAsync();
        Assert.Equal(2, (await service.TakeUnannouncedAsync(releases)).Count);
        Assert.Empty(await service.TakeUnannouncedAsync(releases));
    }

    [Fact]
    public async Task Offline_FirstTimeThrows_LaterKeepsTheLastAnswer()
    {
        var (offline, _) = Make(_ => throw new HttpRequestException("offline"));
        await Assert.ThrowsAsync<HttpRequestException>(() => offline.GetAsync());

        var (service, _) = Make();
        await service.GetAsync();
        var (later, _) = Make(_ => throw new HttpRequestException("offline"));
        Assert.Equal(2, (await later.GetAsync(force: true)).Count);
    }
}
