using System.Net;
using System.Text.Json;
using Shazim.Core.Models;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

/// <summary>Parsing of MusicBrainz / ListenBrainz answers (no network).</summary>
public class MusicBrainzParsingTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void PickRecording_NoRecordingsMeansNothing()
    {
        Assert.Equal((null, null), MusicBrainzService.PickRecording(Json("{}"), "Daft Punk"));
        Assert.Equal((null, null), MusicBrainzService.PickRecording(Json("""{"recordings":{}}"""), "Daft Punk"));
        Assert.Equal((null, null), MusicBrainzService.PickRecording(Json("""{"recordings":[]}"""), "Daft Punk"));
    }

    [Fact]
    public void PickRecording_SkipsLowScoresWhenAsked()
    {
        var root = Json("""
        {"recordings":[
          {"id":"weak","score":60,"first-release-date":"1990","artist-credit":[{"name":"Daft Punk"}]},
          {"id":"strong","score":100,"first-release-date":"2001","artist-credit":[{"name":"Daft Punk"}]}]}
        """);
        Assert.Equal("weak", MusicBrainzService.PickRecording(root, "Daft Punk").Id);
        Assert.Equal(("strong", "2001"), MusicBrainzService.PickRecording(root, "Daft Punk", minScore: 90));
    }

    [Fact]
    public void PickRecording_MatchesArtistWithoutAccentsCaseOrFeaturing()
    {
        var root = Json("""
        {"recordings":[{"id":"a","first-release-date":"2003","artist-credit":[{"name":"BEYONCE"},{"name":"Jay-Z"}]}]}
        """);
        Assert.Equal("a", MusicBrainzService.PickRecording(root, "Beyoncé feat. Jay-Z").Id);
        Assert.Null(MusicBrainzService.PickRecording(root, "Rihanna").Id);
    }

    [Fact]
    public void PickRecording_NoCreditCountsAsSameArtist_DatedBeatsUndated()
    {
        var root = Json("""
        {"recordings":[
          {"id":"undated"},
          {"id":"dated","first-release-date":"2010-05"},
          {"first-release-date":"1900"}]}
        """);
        Assert.Equal(("dated", "2010-05"), MusicBrainzService.PickRecording(root, "Anyone"));
    }

    [Fact]
    public void ParseRecording_FallsBackToSearchDateAndIgnoresUndatedReleases()
    {
        var f = MusicBrainzService.ParseRecording(Json("""
        {"first-release-date":"",
         "releases":[{"title":"Bootleg"},{"title":"Single","date":"2000-11"},{"title":"Album","date":"2001"}]}
        """), "rec-id", "2000-11-13");
        Assert.Equal("rec-id", f.RecordingId);
        Assert.Equal("2000-11-13", f.FirstRelease);
        Assert.Equal("Single", f.OriginalRelease);
        Assert.Empty(f.Credits);
        Assert.False(f.NotFound);
    }

    [Fact]
    public void ParseRecording_RolesWritersAndDuplicates()
    {
        var f = MusicBrainzService.ParseRecording(Json("""
        {"relations":[
           {"type":"instrument","artist":{"name":"Nile Rodgers"}},
           {"type":"mix","artist":{"name":"Mixer"}},
           {"type":"remixer","artist":{"name":"Remixer"}},
           {"type":"producer","artist":{"name":"P"}},
           {"type":"producer","artist":{"name":"P"}},
           {"type":"engineer","artist":{"name":"Not shown"}},
           {"type":"vocal","artist":{"name":" "}},
           {"type":"performance","work":{"relations":[
              {"type":"lyricist","artist":{"name":"L"}},
              {"type":"writer","artist":{"name":"W"}},
              {"type":"publisher","artist":{"name":"Not shown either"}}]}}]}
        """), "id", null);
        Assert.Equal(new[] { "musician|Nile Rodgers", "mix|Mixer", "remixer|Remixer", "producer|P", "lyricist|L", "writer|W" },
            f.Credits.Select(c => c.Key + "|" + c.Value));
        Assert.Null(f.FirstRelease);
        Assert.Null(f.OriginalRelease);
    }

    [Fact]
    public void ParseRecording_AtMostTwelveCredits()
    {
        var relations = string.Join(",", Enumerable.Range(1, 20).Select(i => "{\"type\":\"vocal\",\"artist\":{\"name\":\"Singer " + i + "\"}}"));
        var f = MusicBrainzService.ParseRecording(Json("{\"relations\":[" + relations + "]}"), "id", null);
        Assert.Equal(12, f.Credits.Count);
        Assert.Equal("Singer 1", f.Credits[0].Value);
    }

    [Fact]
    public void PickArtist_ExactNameOnly()
    {
        var root = Json("""
        {"artists":[{"id":"tribute","name":"Daft Punk Tribute"},{"id":"real","name":"daft-punk"}]}
        """);
        Assert.Equal("real", MusicBrainzService.PickArtist(root, "Daft Punk"));
        Assert.Null(MusicBrainzService.PickArtist(root, "Justice"));
        Assert.Null(MusicBrainzService.PickArtist(Json("{}"), "Daft Punk"));
    }

    [Fact]
    public void ParseSimilar_AllGroupsAndOddShapes()
    {
        var root = Json("""
        {"a":[{"similar_artist_name":"Justice"},{"other":"x"}],
         "b":[{"similar_artist_name":"Cassius"},{"similar_artist_name":"JUSTICE"},{"similar_artist_name":""}],
         "meta":"not a list"}
        """);
        Assert.Equal(new[] { "Justice", "Cassius" }, MusicBrainzService.ParseSimilar(root, "Daft Punk"));
        Assert.Empty(MusicBrainzService.ParseSimilar(Json("[]"), "Daft Punk"));
    }
}

/// <summary>The service with a fake network and a temporary cache folder.</summary>
public class MusicBrainzServiceTests : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "shazim_mb_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_cache, recursive: true); } catch (IOException) { }
    }

    private MusicBrainzService NewService(FakeHandler handler) =>
        new(new FakeHttpFactory(handler), new NullLogger<MusicBrainzService>(), _cache);

    private static Track Song(string title = "One More Time", string artist = "Daft Punk") =>
        new() { Id = "t", Title = title, Artist = artist };

    private const string IsrcAnswer = """
    {"recordings":[{"id":"rec-1","first-release-date":"2000-11-13","artist-credit":[{"name":"Daft Punk"}]}]}
    """;
    private const string Lookup = """
    {"first-release-date":"2000-11-13","releases":[{"title":"One More Time","date":"2000-11-13"}],
     "relations":[{"type":"producer","artist":{"name":"Thomas Bangalter"}}]}
    """;

    private static FakeHandler Never() => new(_ => throw new InvalidOperationException("no network expected"));

    [Theory]
    [InlineData("", "Daft Punk")]
    [InlineData("One More Time", " ")]
    public async Task GetFacts_NoTitleOrArtistAsksNothing(string title, string artist)
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, "{}"));
        Assert.Null(await NewService(handler).GetFactsAsync(Song(title, artist), "FRZ"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetFacts_ByIsrcThenCachedInMemoryAndOnDisk()
    {
        var handler = new FakeHandler(req => req.RequestUri!.AbsolutePath.StartsWith("/ws/2/isrc/")
            ? (HttpStatusCode.OK, IsrcAnswer)
            : (HttpStatusCode.OK, Lookup));
        var service = NewService(handler);

        var facts = await service.GetFactsAsync(Song(), "FRZ110000001");
        Assert.NotNull(facts);
        Assert.Equal("rec-1", facts!.RecordingId);
        Assert.Equal("2000-11-13", facts.FirstRelease);
        Assert.Contains(facts.Credits, c => c.Key == "producer" && c.Value == "Thomas Bangalter");

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/ws/2/isrc/FRZ110000001", handler.Requests[0].RequestUri!.AbsolutePath);
        Assert.Equal("/ws/2/recording/rec-1", handler.Requests[1].RequestUri!.AbsolutePath);
        Assert.All(handler.Requests, r => Assert.Contains("Shazim", string.Join(" ", r.Headers.GetValues("User-Agent"))));

        // Same song, other spelling: memory, no new call.
        Assert.Same(facts, await service.GetFactsAsync(Song("One More Time (Radio Edit)", "Daft Punk feat. Romanthony"), "FRZ110000001"));
        Assert.Equal(2, handler.Requests.Count);

        // A new run reads the disk cache.
        var again = await NewService(Never()).GetFactsAsync(Song(), "FRZ110000001");
        Assert.Equal("rec-1", again!.RecordingId);
        Assert.Single(Directory.GetFiles(_cache, "*.json"));
    }

    [Fact]
    public async Task GetFacts_UnknownIsrcFallsBackToSearch()
    {
        var handler = new FakeHandler(req => req.RequestUri!.AbsolutePath switch
        {
            var p when p.StartsWith("/ws/2/isrc/") => (HttpStatusCode.NotFound, ""),
            "/ws/2/recording" => (HttpStatusCode.OK, """{"recordings":[{"id":"rec-2","score":100,"artist-credit":[{"name":"Daft Punk"}]}]}"""),
            _ => (HttpStatusCode.OK, Lookup)
        });

        var facts = await NewService(handler).GetFactsAsync(Song("One More Time - Radio Edit", "Daft Punk & Friends"), "XX");
        Assert.Equal("rec-2", facts!.RecordingId);
        Assert.Equal(3, handler.Requests.Count);
        var query = Uri.UnescapeDataString(handler.Requests[1].RequestUri!.Query);
        Assert.Contains("recording:\"One More Time\" AND artist:\"Daft Punk\"", query);
        Assert.Equal("/ws/2/recording/rec-2", handler.Requests[2].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task GetFacts_SearchQuotesAreEscaped()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, """{"recordings":[]}"""));
        await NewService(handler).GetFactsAsync(Song("Say \"Hi\"", "A\\B"), null);
        var query = Uri.UnescapeDataString(handler.Requests[0].RequestUri!.Query);
        Assert.Contains("recording:\"Say \\\"Hi\\\"\" AND artist:\"A\\\\B\"", query);
    }

    [Fact]
    public async Task GetFacts_NotFoundIsRememberedButShownAsNothing()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK,
            """{"recordings":[{"id":"weak","score":40,"artist-credit":[{"name":"Daft Punk"}]}]}"""));

        Assert.Null(await NewService(handler).GetFactsAsync(Song(), null));
        Assert.Single(handler.Requests); // no ISRC: one search, below the score bar

        var file = Assert.Single(Directory.GetFiles(_cache, "*.json"));
        Assert.True(JsonSerializer.Deserialize<MusicBrainzFacts>(File.ReadAllText(file))!.NotFound);

        // Within 14 days, a new run does not ask again.
        Assert.Null(await NewService(Never()).GetFactsAsync(Song(), null));
    }

    [Fact]
    public async Task GetFacts_OldNotFoundIsAskedAgain()
    {
        var first = new FakeHandler(_ => (HttpStatusCode.OK, """{"recordings":[]}"""));
        Assert.Null(await NewService(first).GetFactsAsync(Song(), null));
        var file = Assert.Single(Directory.GetFiles(_cache, "*.json"));
        File.WriteAllText(file, JsonSerializer.Serialize(new MusicBrainzFacts { NotFound = true, FetchedUtc = DateTime.UtcNow.AddDays(-15) }));

        var second = new FakeHandler(_ => (HttpStatusCode.OK, """{"recordings":[]}"""));
        await NewService(second).GetFactsAsync(Song(), null);
        Assert.Single(second.Requests);
    }

    [Fact]
    public async Task GetFacts_CorruptCacheIsIgnored()
    {
        var first = new FakeHandler(_ => (HttpStatusCode.OK, """{"recordings":[]}"""));
        await NewService(first).GetFactsAsync(Song(), null);
        File.WriteAllText(Assert.Single(Directory.GetFiles(_cache, "*.json")), "{ broken");

        var second = new FakeHandler(_ => (HttpStatusCode.OK, """{"recordings":[]}"""));
        Assert.Null(await NewService(second).GetFactsAsync(Song(), null));
        Assert.Single(second.Requests);
    }

    [Fact]
    public async Task GetFacts_OfflineIsNotCachedAndRetriedNextTime()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.InternalServerError, ""));
        var service = NewService(handler);

        Assert.Null(await service.GetFactsAsync(Song(), null));
        Assert.False(Directory.Exists(_cache) && Directory.GetFiles(_cache).Length > 0);

        Assert.Null(await service.GetFactsAsync(Song(), null));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task GetFacts_GarbageAnswerGivesNothingWithoutThrowing()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, "<html>oops</html>"));
        Assert.Null(await NewService(handler).GetFactsAsync(Song(), null));
    }

    [Fact]
    public async Task Calls_AreSpacedAtLeastOneSecondApart()
    {
        var times = new List<DateTime>();
        var handler = new FakeHandler(req =>
        {
            times.Add(DateTime.UtcNow);
            return req.RequestUri!.AbsolutePath.StartsWith("/ws/2/isrc/") ? (HttpStatusCode.OK, IsrcAnswer) : (HttpStatusCode.OK, Lookup);
        });
        await NewService(handler).GetFactsAsync(Song(), "ISRC");
        Assert.Equal(2, times.Count);
        Assert.True(times[1] - times[0] >= TimeSpan.FromMilliseconds(1000), $"only {(times[1] - times[0]).TotalMilliseconds} ms apart");
    }

    // ===== Similar artists =====

    [Fact]
    public async Task SimilarArtists_FromListenBrainzThenCached()
    {
        var handler = new FakeHandler(req => req.RequestUri!.Host switch
        {
            "musicbrainz.org" => (HttpStatusCode.OK, """{"artists":[{"id":"mbid-1","name":"Daft Punk"}]}"""),
            _ => (HttpStatusCode.OK, """{"x":[{"similar_artist_name":"Justice"},{"similar_artist_name":"Daft Punk"},{"similar_artist_name":"Cassius"}]}""")
        });
        var service = NewService(handler);

        Assert.Equal(new[] { "Justice", "Cassius" }, await service.SimilarArtistsAsync("Daft Punk feat. Pharrell"));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("api.listenbrainz.org", handler.Requests[1].RequestUri!.Host);
        Assert.Equal("/1/lb-radio/artist/mbid-1", handler.Requests[1].RequestUri!.AbsolutePath);

        Assert.Equal(new[] { "Justice", "Cassius" }, await service.SimilarArtistsAsync("daft punk"));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task SimilarArtists_UnknownArtistSkipsListenBrainz()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, """{"artists":[{"id":"x","name":"Somebody Else"}]}"""));
        Assert.Empty(await NewService(handler).SimilarArtistsAsync("Nobody"));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SimilarArtists_ListenBrainzDownGivesEmpty()
    {
        var handler = new FakeHandler(req => req.RequestUri!.Host == "musicbrainz.org"
            ? (HttpStatusCode.OK, """{"artists":[{"id":"mbid-1","name":"Daft Punk"}]}""")
            : (HttpStatusCode.BadGateway, ""));
        Assert.Empty(await NewService(handler).SimilarArtistsAsync("Daft Punk"));
    }
}
