using System.Net;
using Shazim.Core.Lyrics;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class LyricsFinderTests
{
    private const string NetEase = """{"result":{"songs":[{"name":"Alors on danse","artists":[{"name":"Stromae"}]},{"name":"","artists":[]}]}}""";
    private const string Lrclib = """
        [{"trackName":"Papaoutai","artistName":"Stromae","plainLyrics":"Dites-moi d'où il vient"},
         {"trackName":"Alors On Danse","artistName":"stromae","plainLyrics":"Alors on danse"},
         {"trackName":"Formidable","artistName":"Stromae","plainLyrics":"Qui dit étude dit travail"}]
        """;

    private static LyricsFinder Finder(FakeHandler h) => new(new FakeHttpFactory(h), NullLogger<LyricsFinder>.Instance);

    [Fact]
    public async Task Both_sources_are_merged_without_repeats_lyrics_matches_first()
    {
        var handler = new FakeHandler(req => req.RequestUri!.Host.Contains("163") ? (HttpStatusCode.OK, NetEase) : (HttpStatusCode.OK, Lrclib));
        var hits = await Finder(handler).FindAsync("qui dit étude");
        Assert.Equal(new[] { "Alors on danse", "Formidable", "Papaoutai" }, hits!.Select(h => h.Title));
        Assert.Contains("type=1006", handler.Requests[0].RequestUri!.Query);
    }

    [Fact]
    public async Task Offline_returns_null_and_short_phrases_nothing()
    {
        var finder = Finder(new FakeHandler(_ => (HttpStatusCode.ServiceUnavailable, "")));
        Assert.Null(await finder.FindAsync("alors on danse"));
        Assert.Empty((await finder.FindAsync("al"))!);
    }

    [Fact]
    public void Broken_answers_give_no_hits()
    {
        Assert.Empty(LyricsFinder.ParseNetEase("{ nope"));
        Assert.Empty(LyricsFinder.ParseLrclib("{}", "x"));
    }
}
