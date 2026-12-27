using System.Net;
using Shazim.Core.Lyrics;
using Shazim.Core.Models;
using Shazim.Core.Services;
using Shazim.Core.Video;
using Xunit;

namespace Shazim.Tests;

/// <summary>The song and not its clip, and lyrics timed for that song.</summary>
public class SongVersionTests
{
    private static string Row(string id, string title, string line) =>
        "{\"musicResponsiveListItemRenderer\":{\"playlistItemData\":{\"videoId\":\"" + id + "\"},\"thumbnail\":{\"thumbnails\":[{\"url\":\"https://lh3.example/a=w60-h60-l90\"}]}," +
        "\"flexColumns\":[{\"musicResponsiveListItemFlexColumnRenderer\":{\"text\":{\"runs\":[{\"text\":\"" + title + "\"}]}}}," +
        "{\"musicResponsiveListItemFlexColumnRenderer\":{\"text\":{\"runs\":[{\"text\":\"" + line + "\"}]}}}]}}";

    private static string Answer(params string[] rows) => "{\"contents\":[{\"deep\":{\"list\":[" + string.Join(",", rows) + "]}}]}";
    private static readonly Track Bad = new() { Id = "x", Title = "Bad (2012 Remaster)", Artist = "Michael Jackson", DurationMs = 247_000 };

    [Fact]
    public void Parse_ReadsSongsAndLengths()
    {
        var s = Assert.Single(YouTubeMusicSearch.Parse(Answer(Row("-DlMoJ2V6uk", "Bad", "Michael Jackson • Bad • 4:08"), Row("nope", "Bad", "X • Y • 1:00"), Row("dsUXAEzaC3Q", "Bad", "no length")), "song"));
        Assert.Equal(("-DlMoJ2V6uk", "Bad", "Michael Jackson", "Bad", 248.0, "https://lh3.example/a=w600-h600-l90"), (s.Id, s.Title, s.Channel, s.Album, s.Seconds, s.ThumbnailUrl));
        Assert.Equal(3723, YouTubeMusicSearch.Parse(Answer(Row("dsUXAEzaC3Q", "Set", "DJ • 5 views • 1:02:03")), "clip")[0].Seconds);
        Assert.Empty(YouTubeMusicSearch.Parse("{}", "song"));
    }

    [Fact]
    public void Best_KeepsTheSongAtItsLength_AndDropsOtherSongsAndCovers()
    {
        var songs = YouTubeMusicSearch.Parse(Answer(
            Row("aaaaaaaaaaa", "Bad", "Michael Jackson • Live at Wembley • 5:40"),
            Row("bbbbbbbbbbb", "Thriller", "Michael Jackson • Thriller • 5:58"),
            Row("ccccccccccc", "Bad (Guitar Cover)", "Papa Noel • Covers • 4:07"),
            Row("ddddddddddd", "Bad", "Michael Jackson • Moonwalker • 6:10"),
            Row("-DlMoJ2V6uk", "Bad", "Michael Jackson • Bad • 4:08")), "song");
        Assert.Equal(new[] { "-DlMoJ2V6uk", "ddddddddddd" }, YouTubeMusicSearch.Best(songs, Bad).Select(c => c.Id));
    }

    [Fact]
    public void Best_ClipsMayBeLonger_OfficialOnesAreKnown()
    {
        var clips = YouTubeMusicSearch.Best(YouTubeMusicSearch.Parse(Answer(
            Row("Sd4SJVsTulc", "Bad (Official Video)", "Michael Jackson • 130M views • 18:06"),
            Row("fffffffffff", "Michael Jackson - Bad", "Some Fan • 2 views • 4:07")), "clip"), Bad);
        Assert.Equal("Sd4SJVsTulc", clips[0].Id);
        Assert.True(YouTubeMusicSearch.IsOfficial(clips[0], Bad));
        Assert.False(YouTubeMusicSearch.IsOfficial(clips[1], Bad));
    }

    [Fact]
    public void PlayOrder_ListensToTheSong_EvenWhenAClipWasChosenToWatch()
    {
        var l = new VideoLookup { ChosenId = "Sd4SJVsTulc", Candidates = { new() { Id = "dsUXAEzaC3Q", Kind = "clip" }, new() { Id = "Sd4SJVsTulc", Kind = "clip" }, new() { Id = "-DlMoJ2V6uk", Kind = "song" } } };
        Assert.Equal("-DlMoJ2V6uk", l.PlayOrder.First().Id);
        Assert.Equal("Sd4SJVsTulc", l.Clip!.Id);
    }

    [Fact]
    public void Lyrics_OfTheClosestLength_AreKept()
    {
        LyricsService.LrclibItem Item(double seconds, string name) => new() { TrackName = "Bad", ArtistName = "Michael Jackson", AlbumName = name, SyncedLyrics = "[00:01.00]x", Duration = seconds };
        Assert.Equal("right", LyricsService.Pick(new[] { Item(260, "clip"), Item(250, "near"), Item(247.4, "right") }, Bad)!.AlbumName);
        // The words of another version are better than nothing, but plain lyrics win over wrong times.
        var plain = new LyricsService.LrclibItem { TrackName = "Bad", ArtistName = "Michael Jackson", AlbumName = "plain", PlainLyrics = "x", Duration = 247 };
        Assert.Equal("plain", LyricsService.Pick(new[] { Item(1080, "clip"), plain }, Bad)!.AlbumName);
    }
}

public class FreeMusicTests
{
    [Fact]
    public void Audius_KeepsWhatAnyoneMayHear_AndKnowsWhatMayBeKept()
    {
        var l = Shazim.Core.Catalog.FreeMusicService.ParseAudius("""
        {"data":[{"id":"JNXQ74Z","title":"One","duration":200,"is_downloadable":true,"is_streamable":true,"user":{"name":"Ann"},"artwork":{"480x480":"https://x.example/a.jpg"}},
                 {"id":"AAAAAA","title":"Two","duration":100,"is_downloadable":true,"is_download_gated":true,"user":{"name":"Bob"}},
                 {"id":"BBBBBB","title":"Paid","is_stream_gated":true},{"id":"../x","title":"Bad"}]}
        """);
        Assert.Equal(new[] { "audius:JNXQ74Z", "audius:AAAAAA" }, l.Select(t => t.Id));
        Assert.True(Shazim.Core.Catalog.FreeMusicService.CanDownload(l[0]));
        Assert.False(Shazim.Core.Catalog.FreeMusicService.CanDownload(l[1]));
    }

    [Fact]
    public void Archive_ListsEachSongOnce_OnlyUnderAFreeLicence()
    {
        string Album(string licence) => "{\"metadata\":{\"identifier\":\"mia061\",\"title\":\"EP\",\"creator\":[\"Paavoharju\"],\"licenseurl\":\"" + licence + "\"},\"files\":[" +
            """{"name":"02 b_vbr.mp3","original":"02 b.wav","track":"2/2","title":"B","length":"4:05"},{"name":"01 a.mp3","track":"1","title":"A","length":"61.5"},{"name":"02 b_64kb.mp3","original":"02 b.wav","track":"2","title":"B"},{"name":"cover.jpg"}]}""";
        var l = Shazim.Core.Catalog.FreeMusicService.ParseArchiveFiles(Album("http://creativecommons.org/licenses/by-nd/2.5/"));
        Assert.Equal(new[] { "A", "B" }, l.Select(t => t.Title));
        Assert.Equal((61500L, 245000L, "CC BY-ND", "https://archive.org/download/mia061/01%20a.mp3"), (l[0].DurationMs, l[1].DurationMs, l[0].Label, l[0].PreviewUrl));
        Assert.Empty(Shazim.Core.Catalog.FreeMusicService.ParseArchiveFiles(Album("")));
    }

    [Fact]
    public void Commute_LastsTheJourney()
    {
        var songs = Enumerable.Range(0, 60).Select(i => new Track { Id = "t" + i, DurationMs = (150 + i * 7 % 113) * 1000 }).ToList();
        for (int seed = 0; seed < 5; seed++)
        {
            var l = Shazim.Core.Player.Commute.Pick(songs, 25 * 60, new Random(seed));
            Assert.InRange(l.Sum(t => t.DurationMs) / 1000, 25 * 60 - 1, 25 * 60);
            Assert.Equal(l.Count, l.Distinct().Count());
        }
        Assert.Single(Shazim.Core.Player.Commute.Pick(songs.Take(1), 3600));
        Assert.Empty(Shazim.Core.Player.Commute.Pick(new[] { new Track { Id = "x" } }, 600));
    }

    [Fact]
    public void Merge_ShowsEachSongOnce_BestMatchesFirst()
    {
        Track T(string id, string artist, string title) => new() { Id = id, Artist = artist, Title = title };
        var l = Shazim.Core.Catalog.MusicSearch.Merge("bad jackson", new() { T("1", "Wale", "Bad"), T("2", "Michael Jackson", "Bad") }, new() { T("3", "Michael Jackson", "Bad (Remastered)"), T("4", "Michael Jackson", "Bad Girl") });
        Assert.Equal(new[] { "2", "4", "1" }, l.Select(t => t.Id));
    }
}

public class SongSearchFailureTests
{
    [Theory]
    [InlineData("One More Time", "Discovery", true)]
    [InlineData("Not Afraid", "Recovery", true)]
    [InlineData("Crescendolls", "Alive 2007", true)]
    [InlineData("One More Time", "Best Covers", false)]
    [InlineData("One More Time (Live)", "Discovery", false)]
    [InlineData("One More Time (Remixed)", "Discovery", false)]
    public void Best_ReadsWholeWords(string title, string album, bool kept)
    {
        var track = new Track { Id = "x", Title = Shazim.Core.Services.TrackExtrasService.CleanTitle(title), Artist = "A", DurationMs = 200_000 };
        Assert.Equal(kept, YouTubeMusicSearch.Best(new[] { new VideoCandidate { Id = "aaaaaaaaaaa", Title = title, Channel = "A", Album = album, Seconds = 200, Kind = "song" } }, track).Count == 1);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, 2)] // a slow network: once more
    [InlineData(HttpStatusCode.TooManyRequests, 1)]    // a refusal: not insisted on
    public async Task Search_TriesAgain_ExceptAfterARefusal(HttpStatusCode answer, int asked)
    {
        var dir = Path.Combine(Path.GetTempPath(), "shazim-busy-" + Guid.NewGuid().ToString("N"));
        var handler = new FakeHandler(r => r.RequestUri!.Host == "music.youtube.com" ? (answer, "") : (HttpStatusCode.OK, "{}"));
        var service = new YouTubeVideoService(new FakeHttpFactory(handler), new NullLogger<YouTubeVideoService>(), () => null, dir);
        var ex = await Assert.ThrowsAsync<YouTubeLookupException>(() => service.FindAsync(new Track { Id = "x", Title = "Bad", Artist = "Michael Jackson" }));
        Assert.Equal((YouTubeProblem.Busy, asked), (ex.Problem, handler.Requests.Count(r => r.RequestUri!.Host == "music.youtube.com")));
    }
}
