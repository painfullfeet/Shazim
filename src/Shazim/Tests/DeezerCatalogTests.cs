using System.Net;
using Shazim.Core.Catalog;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class DeezerCatalogTests
{
    private const string ArtistSearch = """
        {"data":[
          {"id":1,"name":"Daft Punk Tribute","picture_xl":"https://e-cdns-images.dzcdn.net/images/artist/aaa/1000x1000.jpg","nb_fan":12,"link":"https://www.deezer.com/artist/1"},
          {"id":27,"name":"Daft Punk","picture_xl":"https://e-cdns-images.dzcdn.net/images/artist/bbb/1000x1000.jpg","nb_fan":4200000,"link":"https://www.deezer.com/artist/27"}
        ]}
        """;

    private const string Top = """
        {"data":[
          {"id":3135556,"title":"Get Lucky","duration":369,"preview":"https://cdns-preview-1.dzcdn.net/stream/x.mp3","link":"https://www.deezer.com/track/3135556",
           "artist":{"name":"Daft Punk"},"album":{"title":"Random Access Memories","cover_xl":"https://e-cdns-images.dzcdn.net/images/cover/c/1000x1000.jpg"}},
          {"id":2,"title":"Get Lucky","duration":250,"artist":{"name":"Daft Punk"},"album":{"title":"Other"}},
          {"id":3,"title":"Hidden","readable":false,"artist":{"name":"Daft Punk"}},
          {"id":4,"title":"Unsafe","preview":"http://insecure.example/x.mp3","artist":{"name":"Daft Punk"},"album":{"cover_xl":"javascript:alert(1)"}}
        ]}
        """;

    private const string Albums = """
        {"data":[
          {"id":10,"title":"Homework","release_date":"1997-01-20","record_type":"album","cover_xl":"https://e-cdns-images.dzcdn.net/images/cover/h/1000x1000.jpg"},
          {"id":11,"title":"Random Access Memories","release_date":"2013-05-17","record_type":"album"},
          {"id":12,"title":"Random Access Memories","release_date":"2013-05-20","record_type":"album"},
          {"id":13,"title":"Lost","release_date":"0000-00-00","record_type":"single"}
        ]}
        """;

    private static (DeezerCatalogService Service, FakeHandler Handler) Make()
    {
        var handler = new FakeHandler(r =>
        {
            var path = r.RequestUri!.AbsolutePath;
            return path switch
            {
                "/search/artist" => (HttpStatusCode.OK, ArtistSearch),
                "/artist/27/top" => (HttpStatusCode.OK, Top),
                "/artist/27/albums" => (HttpStatusCode.OK, Albums),
                "/artist/27/related" => (HttpStatusCode.OK, ArtistSearch),
                _ => (HttpStatusCode.OK, """{"error":{"type":"DataException","message":"no data","code":800}}""")
            };
        });
        return (new DeezerCatalogService(new FakeHttpFactory(handler), new NullLogger<DeezerCatalogService>()), handler);
    }

    [Fact]
    public async Task FindArtist_PicksTheExactName_AndSendsOnlyTheMainArtist()
    {
        var (deezer, handler) = Make();
        var artist = await deezer.FindArtistAsync("Daft Punk feat. Pharrell Williams");
        Assert.NotNull(artist);
        Assert.Equal(27, artist!.Id);
        Assert.Equal(4200000, artist.Fans);
        Assert.Contains("q=Daft%20Punk", handler.Requests[0].RequestUri!.Query);
        Assert.DoesNotContain("Pharrell", handler.Requests[0].RequestUri!.Query);
    }

    [Fact]
    public async Task FindArtist_IgnoresAccentsAndCase_ButNotOtherNames()
    {
        var (deezer, _) = Make();
        Assert.NotNull(await deezer.FindArtistAsync("DAFT PUNK"));
        Assert.Null(await deezer.FindArtistAsync("Justice"));
    }

    [Fact]
    public async Task TopTracks_KeepsPlayableHttpsSongsOncePerTitle()
    {
        var (deezer, _) = Make();
        var top = await deezer.TopTracksAsync(27);
        Assert.Equal(new[] { "Get Lucky", "Unsafe" }, top.Select(t => t.Title));
        var lucky = top[0];
        Assert.Equal("deezer:3135556", lucky.Id);
        Assert.Equal(369_000, lucky.DurationMs);
        Assert.Equal("Random Access Memories", lucky.Album);
        Assert.StartsWith("https://", lucky.PreviewUrl);
        Assert.Equal("https://www.deezer.com/track/3135556", lucky.FindLink("Deezer"));
        Assert.Equal("", top[1].PreviewUrl);      // http refused
        Assert.Equal("", top[1].AlbumArtUrl);     // javascript: refused
    }

    [Fact]
    public async Task Albums_NewestFirst_OnePerTitle_UnknownDatesBlank()
    {
        var (deezer, _) = Make();
        var albums = await deezer.AlbumsAsync(27);
        Assert.Equal(new[] { "Random Access Memories", "Homework", "Lost" }, albums.Select(a => a.Title));
        Assert.Equal("2013", albums[0].Year);
        Assert.Equal("", albums[2].ReleaseDate);
        Assert.Equal(new DateTime(1997, 1, 20), albums[1].Released);
    }

    [Fact]
    public async Task Answers_AreKeptInMemory()
    {
        var (deezer, handler) = Make();
        await deezer.TopTracksAsync(27);
        await deezer.TopTracksAsync(27);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DeezerErrors_GiveEmptyLists()
    {
        var (deezer, _) = Make();
        Assert.Empty(await deezer.TopTracksAsync(999));
        Assert.Null(await deezer.GetArtistAsync(999));
    }

    [Fact]
    public async Task Offline_Throws()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("offline"));
        var deezer = new DeezerCatalogService(new FakeHttpFactory(handler), new NullLogger<DeezerCatalogService>());
        await Assert.ThrowsAsync<HttpRequestException>(() => deezer.FindArtistAsync("Daft Punk"));
    }
}
