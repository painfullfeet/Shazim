using System.Net;
using Shazim.Core.Catalog;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class ChartsTests
{
    private const string Feed = """
        {"feed":{"title":"Top Songs","country":"fr","results":[
          {"artistName":"Aya Nakamura","id":"1700000001","name":"Djadja","releaseDate":"2018-08-24","kind":"songs",
           "artworkUrl100":"https://is1-ssl.mzstatic.com/image/thumb/Music/x/100x100bb.jpg",
           "genres":[{"genreId":"14","name":"Pop"},{"genreId":"34","name":"Music"}],
           "url":"https://music.apple.com/fr/album/djadja/1?i=1700000001"},
          {"artistName":"Aya Nakamura","id":"1700000001","name":"Djadja"},
          {"artistName":"No Id","name":"Missing"},
          {"artistName":"Bad","id":"12a","name":"Letters in id"},
          {"artistName":"Unsafe","id":"3","name":"Http art","artworkUrl100":"http://example.com/a.jpg","url":"javascript:alert(1)"}
        ]}}
        """;

    [Fact]
    public void Parse_KeepsValidSongsOnce_HttpsOnly()
    {
        var tracks = ChartsService.Parse(Feed);
        Assert.Equal(new[] { "Djadja", "Http art" }, tracks.Select(t => t.Title));
        var first = tracks[0];
        Assert.Equal("itunes:1700000001", first.Id);
        Assert.Equal("Pop", first.Genre);
        Assert.Equal("2018", first.ReleaseYear);
        Assert.EndsWith("600x600bb.jpg", first.AlbumArtUrl);
        Assert.Equal("https://music.apple.com/fr/album/djadja/1?i=1700000001", first.FindLink("Apple Music"));
        Assert.Equal("", tracks[1].AlbumArtUrl);
        Assert.DoesNotContain(tracks[1].ExternalLinks, l => l.Url.StartsWith("javascript", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"feed":{}}""")]
    public void Parse_BadAnswers_GiveNothing(string json) => Assert.Empty(ChartsService.Parse(json));

    [Fact]
    public async Task Top_SendsOnlyTheCountry_AndKeepsTheChart()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Feed));
        var charts = new ChartsService(new FakeHttpFactory(handler), new NullLogger<ChartsService>());
        var top = await charts.TopAsync("BE", 50);
        top[0].Title = "changed by a caller";
        var again = await charts.TopAsync("be", 50);
        Assert.Single(handler.Requests);
        Assert.Equal("https://rss.marketingtools.apple.com/api/v2/be/music/most-played/50/songs.json", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("Djadja", again[0].Title); // each caller gets its own copy
    }

    [Fact]
    public async Task Top_RefusesStrangeCountryCodes()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Feed));
        var charts = new ChartsService(new FakeHttpFactory(handler), new NullLogger<ChartsService>());
        await charts.TopAsync("../../x", 50);
        Assert.Matches(@"/api/v2/[a-z]{2}/music/", handler.Requests[0].RequestUri!.AbsolutePath);
    }
}
