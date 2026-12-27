using System.Net;
using System.Text;
using System.Xml;
using Shazim.Core.Logging;
using Shazim.Core.Podcasts;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class PodcastFeedTests
{
    private const string Url = "https://feeds.example.com/show";

    internal static string Feed(string items) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd" xmlns:content="http://purl.org/rss/1.0/modules/content/">
        <channel><title>Mon podcast</title><itunes:author>Moi</itunes:author><itunes:image href="https://x.fr/a.jpg"/>
        <description><![CDATA[<p>Bonjour &amp; bienvenue</p>]]></description>{items}</channel></rss>
        """;

    internal static string Item(string guid, string date = "Sat, 26 Dec 2026 17:17:00 GMT", string audio = "https://x.fr/e.mp3") =>
        $"""<item><title>Épisode {guid}</title><guid>{guid}</guid><pubDate>{date}</pubDate><itunes:duration>1:02:03</itunes:duration><enclosure url="{audio}" type="audio/mpeg" length="1"/></item>""";

    private static Task<PodcastFeed.Content> Read(string xml, int max = int.MaxValue) =>
        PodcastFeed.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(xml)), Url, max);

    [Fact]
    public async Task Read_ShowAndEpisodes_NewestFirst()
    {
        var c = await Read(Feed(Item("old", "Fri, 25 Dec 2026 08:00:00 +0100") + Item("new")));
        Assert.Equal(("Mon podcast", "Moi", "https://x.fr/a.jpg", "Bonjour & bienvenue"), (c.Title, c.Author, c.ArtworkUrl, c.Description));
        Assert.Equal(new[] { "Épisode new", "Épisode old" }, c.Episodes.Select(e => e.Title));
        Assert.Equal(3723, c.Episodes[0].DurationSeconds);
        Assert.Equal(new DateTime(2026, 12, 25, 7, 0, 0, DateTimeKind.Utc), c.Episodes[1].PublishedUtc);
        Assert.StartsWith(PodcastService.TrackPrefix, c.Episodes[0].Id);
        Assert.NotEqual(c.Episodes[0].Id, c.Episodes[1].Id);
    }

    [Fact]
    public async Task Read_NoSpacesBetweenElements_LosesNothing()
    {
        // The reader already stands on the next element after each one: a further step would skip every other episode.
        var c = await Read(Feed(string.Concat(Enumerable.Range(0, 7).Select(i => Item("e" + i)))));
        Assert.Equal(7, c.Episodes.Count);
    }

    [Fact]
    public async Task Read_CutFeed_KeepsWhatCame() =>
        Assert.Equal(2, (await Read(Feed(Item("a") + Item("b") + "<item><title>c"))).Episodes.Count);

    [Fact]
    public async Task Read_NotAFeed_Throws() => await Assert.ThrowsAnyAsync<XmlException>(() => Read("<html><body>404<br></body>"));

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData(@"\\server\share\a.mp3")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public async Task Read_AudioThatIsNotOnTheWeb_IsLeftOut(string audio) =>
        Assert.Empty((await Read(Feed(Item("a", audio: audio)))).Episodes);

    [Fact]
    public async Task Read_EntityBomb_IsNotExpanded()
    {
        var xml = Feed(Item("a")).Replace("<rss", "<!DOCTYPE r [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;\">]><rss").Replace("Épisode a", "&b;");
        var ex = await Record.ExceptionAsync(async () => Assert.DoesNotContain("aaaa", string.Concat((await Read(xml)).Episodes.Select(e => e.Title))));
        Assert.True(ex is null or XmlException);
    }

    [Fact]
    public async Task Read_StopsAtMax() => Assert.Equal(2, (await Read(Feed(Item("a") + Item("b") + Item("c")), 2)).Episodes.Count);

    [Theory]
    [InlineData("3723", 3723)]
    [InlineData("62:03", 3723)]
    [InlineData("1:02:03", 3723)]
    [InlineData("", 0)]
    [InlineData("une heure", 0)]
    [InlineData("-5", 0)]
    public void Seconds_AllFormats(string text, int expected) => Assert.Equal(expected, PodcastFeed.Seconds(text));

    [Theory]
    [InlineData("Sat, 26 Dec 2026 17:17:00 GMT", 17)]
    [InlineData("Mon, 26 Dec 2026 17:17:00 +0000", 17)] // it was a Saturday
    [InlineData("26 Dec 2026 12:17:00 EST", 17)]
    [InlineData("2026-12-26T18:17:00+01:00", 17)]
    public void Date_AllFormats(string text, int hour) => Assert.Equal(new DateTime(2026, 12, 26, hour, 17, 0), PodcastFeed.Date(text));

    [Fact]
    public void Date_Unreadable_IsTheOldest() => Assert.Equal(DateTime.MinValue, PodcastFeed.Date("hier"));

    [Fact]
    public void EpisodeText_KeepsTheGist_AndFindsLinksAndChapters()
    {
        const string text = "L'actu du jour.\nPour nous suivre :\nLe site : https://www.a.fr/b.\n00:00 Intro\n(1:02:03) Fin à 20:30";
        Assert.Equal("L'actu du jour.\n00:00 Intro\n(1:02:03) Fin à 20:30", EpisodeText.Summary(text));
        Assert.Equal("https://a.fr", EpisodeText.Summary("https://a.fr")); // nothing but links: kept
        Assert.Equal("Le film et/ou la série.", EpisodeText.Summary("Le film et/ou la série.\nLettre : a.fr/lettre"));
        Assert.Equal("https://a.fr/lettre", EpisodeText.Parts("Lettre : a.fr/lettre.")[1].Url);
        var parts = EpisodeText.Parts(text);
        Assert.Equal(text.Replace("https://www.", ""), string.Concat(parts.Select(p => p.Text)));
        Assert.Equal("https://www.a.fr/b", Assert.Single(parts, p => p.Url != null).Url);
        Assert.Equal(new int?[] { 0, 3723 }, parts.Where(p => p.Seconds != null).Select(p => p.Seconds));
    }

    [Fact]
    public void PlainText_DropsHtml() =>
        Assert.Equal("Un\nDeux & trois", PodcastFeed.PlainText("<p>Un</p><b>Deux</b> &amp; <a href='https://x.fr'>trois</a><br/>"));

    [Fact]
    public void Opml_RoundTrip()
    {
        var shows = PodcastFeed.FromOpml(PodcastFeed.ToOpml(new[] { new PodcastShow { Title = "A & \"B\"", FeedUrl = Url }, new PodcastShow { Title = "sans flux" } }));
        var s = Assert.Single(shows);
        Assert.Equal(("A & \"B\"", Url), (s.Title, s.FeedUrl));
    }

    [Fact]
    public void Opml_OtherFile_Throws() => Assert.Throws<XmlException>(() => PodcastFeed.FromOpml("<rss/>"));
}

public sealed class PodcastServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shazim_podcasts_" + Guid.NewGuid().ToString("N"));
    private readonly PodcastShow _show = new() { Id = "7", Title = "Mon podcast", FeedUrl = "https://feeds.example.com/show" };
    private readonly PodcastEpisode _episode = new() { Id = "podcast:abc", Title = "Un", AudioUrl = "https://x.fr/e.mp3", DurationSeconds = 1000 };

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private PodcastService Service(Func<HttpRequestMessage, (HttpStatusCode, string)>? answer = null) => Service(new FakeHandler(answer ?? (_ => (HttpStatusCode.NotFound, ""))));
    private PodcastService Service(HttpMessageHandler handler) => new(new FakeHttpFactory(handler), new NullLogger<PodcastService>(), _dir);

    private static string Lookup(string latest) =>
        $$"""{"results":[{"collectionId":7,"collectionName":"Mon podcast","artistName":"Moi","feedUrl":"https://feeds.example.com/show","artworkUrl600":"https://x.fr/a.jpg","releaseDate":"{{latest}}"},{"collectionId":8,"collectionName":"Sans flux"}]}""";

    [Fact]
    public async Task Search_KeepsPodcastsThatAppleListsWithoutFeed()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Lookup("2026-12-26T17:17:00Z")));
        var l = await Service(handler).SearchAsync(" l'info & co ", "BE");
        Assert.Equal(new[] { ("7", "Moi"), ("8", "") }, l.Select(s => (s.Id, s.Author)));
        Assert.Contains("country=be&term=l%27info%20%26%20co", handler.Requests[0].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Chart_ThenOpen_FindsTheFeed()
    {
        const string chart = """{"feed":{"entry":{"im:name":{"label":"Mon podcast"},"im:artist":{"label":"Moi"},"id":{"attributes":{"im:id":"7"}},"im:image":[{"label":"https://x.fr/55x55bb.png"},{"label":"https://x.fr/170x170bb.png"}]}}}""";
        var service = Service(r => (HttpStatusCode.OK, r.RequestUri!.AbsoluteUri switch
        {
            var u when u.Contains("/rss/") => chart,
            var u when u.Contains("/lookup") => Lookup("2026-12-26T17:17:00Z"),
            _ => PodcastFeedTests.Feed(PodcastFeedTests.Item("a")),
        }));
        var show = Assert.Single(await service.TopAsync("FR"));
        Assert.Equal("https://x.fr/600x600bb.jpg", show.ArtworkUrl);
        Assert.Single(await service.EpisodesAsync(show));
        Assert.Equal("https://feeds.example.com/show", show.FeedUrl);
    }

    [Theory] // as Radio France's podcasts are at Apple
    [InlineData("""{"data":[{"title":"Autre","author":"France Inter","xmlURL":"https://x.fr/1"},{"title":"Les odyssées","author":"Quelqu'un","xmlURL":"https://x.fr/2"},{"title":"Les odyssées","author":"France Inter","xmlURL":"https://x.fr/3"}]}""", "[]", "https://x.fr/3")]
    [InlineData("""{"data":[]}""", """[{"title":"Les Odyssées","author":"France Inter (podcast@radiofrance.com)","url":"http://radiofrance-podcast.net/podcast09/rss_20108.xml"}]""", "https://radiofrance-podcast.net/podcast09/rss_20108.xml")]
    [InlineData("oops", """[{"title":"Autre","author":"","url":"https://x.fr/1"}]""", null)]
    public async Task Open_WithoutFeedAtApple_AsksOpenDirectories(string fyyd, string gpodder, string? feed)
    {
        var service = Service(r => (HttpStatusCode.OK, r.RequestUri!.Host switch
        {
            "itunes.apple.com" => """{"results":[{"collectionId":9,"collectionName":"Les Odyssées","artistName":"France Inter"}]}""",
            "api.fyyd.de" => fyyd,
            "gpodder.net" => gpodder,
            _ => PodcastFeedTests.Feed(PodcastFeedTests.Item("a")),
        }));
        var show = new PodcastShow { Id = "9", Title = "Les Odyssées", Author = "France Inter" };
        if (feed == null) { await Assert.ThrowsAsync<PodcastWithoutFeedException>(() => service.EpisodesAsync(show)); return; }
        Assert.Single(await service.EpisodesAsync(show));
        Assert.Equal(feed, show.FeedUrl);
    }

    [Fact]
    public async Task Follow_IsKept_AndNewEpisodesAreCountedUntilSeen()
    {
        Service().SetFollowed(_show, true);
        var latest = DateTime.UtcNow.AddMinutes(5).ToString("o");
        var service = Service(_ => (HttpStatusCode.OK, Lookup(latest)));
        Assert.True(service.IsFollowed(new PodcastShow { FeedUrl = _show.FeedUrl })); // read back from disk; same feed, no id
        Assert.Equal(0, service.NewCount);
        await service.CheckNewAsync();
        Assert.Equal(1, service.NewCount);
        service.MarkSeen(_show);
        Assert.Equal(0, service.NewCount);
        await service.CheckNewAsync();
        Assert.Equal(0, service.NewCount);
        service.SetFollowed(_show, false);
        Assert.Empty(Service().Followed());
    }

    [Fact]
    public void Position_IsKept_ThenFinished()
    {
        var service = Service();
        service.Remember(_show, _episode);
        service.SavePosition(_episode.Id, 400, 1000);
        Assert.Equal(400, Assert.Single(Service().InProgress()).Position);
        service.SavePosition(_episode.Id, 985, 1000);
        Assert.Empty(service.InProgress());
        Assert.True(Service().Find(_episode.Id)!.Done);
    }

    [Fact]
    public void Position_VeryShortEpisode_IsNotFinishedAtOnce()
    {
        var service = Service();
        service.Remember(_show, _episode);
        service.SavePosition(_episode.Id, 5, 25);
        Assert.False(service.Find(_episode.Id)!.Done);
    }

    [Fact]
    public void Remember_KeepsDownloads_WhenOldPlacesGo()
    {
        var service = Service();
        service.Remember(_show, _episode).File = "abc.mp3";
        for (int i = 0; i < 510; i++) service.Remember(_show, new PodcastEpisode { Id = "podcast:" + i });
        Assert.NotNull(service.Find(_episode.Id));
        Assert.Null(service.Find("podcast:0"));
        Assert.NotNull(service.Find("podcast:509"));
    }

    [Fact]
    public void UnreadableFile_IsKeptAside()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "podcasts.json"), "{oops");
        Service().SetFollowed(_show, true);
        Assert.Equal("{oops", File.ReadAllText(Path.Combine(_dir, "podcasts.json.bad")));
    }

    private sealed class AudioHandler(string type, int sent, int announced) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var content = new StreamContent(new MemoryStream(new byte[sent]));
            content.Headers.ContentType = new(type);
            content.Headers.ContentLength = announced;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [Fact]
    public async Task Download_IsKept_ThenDeleted()
    {
        var service = Service(new AudioHandler("audio/x-m4a", 300_000, 300_000));
        Assert.True(await service.DownloadAsync(_show, _episode));
        var state = Assert.Single(Service().Downloaded());
        Assert.EndsWith("abc.m4a", service.FileOf(state));
        Assert.Null(service.DownloadProgress(_episode.Id));
        Assert.True(service.DeleteDownload(_episode.Id));
        Assert.Empty(service.Downloaded());
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "podcasts")));
    }

    [Theory]
    [InlineData("audio/mpeg", 100, 200)] // cut
    [InlineData("text/html", 100, 100)]  // a page instead of the episode
    [InlineData("audio/mpeg", 0, 0)]
    public async Task Download_Incomplete_LeavesNothing(string type, int sent, int announced)
    {
        var service = Service(new AudioHandler(type, sent, announced));
        await Assert.ThrowsAnyAsync<Exception>(() => service.DownloadAsync(_show, _episode));
        Assert.Empty(service.Downloaded());
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "podcasts")));
        Assert.Null(service.DownloadProgress(_episode.Id));
    }

    [Fact]
    public void ImportOpml_AddsOnlyNewOnes()
    {
        var service = Service();
        service.SetFollowed(_show, true);
        var opml = PodcastFeed.ToOpml(new[] { _show, new PodcastShow { Title = "Autre", FeedUrl = "https://y.fr/rss" } });
        Assert.Equal(1, service.ImportOpml(opml));
        Assert.Equal(0, service.ImportOpml(opml));
        Assert.Equal(2, service.Followed().Count);
    }

    [Fact]
    public void ToTrack_IsAPodcast()
    {
        var t = Service().Remember(_show, _episode).ToTrack();
        Assert.True(PodcastService.IsPodcast(t));
        Assert.Equal(("Un", "Mon podcast", 1_000_000L), (t.Title, t.Artist, t.DurationMs));
        Assert.False(PodcastService.IsPodcast(TestDb.Track("itunes:1")));
    }
}
