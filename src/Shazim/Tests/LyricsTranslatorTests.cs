using System.Net;
using Shazim.Core.Lyrics;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class LyricsTranslatorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shazim-tr-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private const string Answer = """
        [[["Courir dans la nuit\n","夜に駆ける\n",null,null,10],["Comme pour couler","沈むように",null,null,10],[null,null,"Courir dans la nuit\nComme pour couler","Yoru ni kakeru\nShizumu yō ni"]],null,"ja",null,null,null,1]
        """;

    private static TrackLyrics Lyrics() => TrackLyrics.FromLrc("[00:01.00]夜に駆ける\n[00:03.00]\n[00:05.00]沈むように", null, source: "LRCLIB");

    private LyricsTranslator Service(FakeHandler h) => new(new FakeHttpFactory(h), NullLogger<LyricsTranslator>.Instance, _dir);

    [Fact]
    public void Parse_reads_translation_romanization_and_language()
    {
        var p = LyricsTranslator.Parse(Answer)!.Value;
        Assert.Equal("Courir dans la nuit\nComme pour couler", p.Translation);
        Assert.Equal("Yoru ni kakeru\nShizumu yō ni", p.Romanized);
        Assert.Equal("ja", p.Language);
    }

    [Fact]
    public async Task Each_line_gets_its_translation_and_empty_lines_are_skipped()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, Answer));
        var extras = await Service(handler).GetAsync("t1", Lyrics(), "fr");
        Assert.Equal(new string?[] { "Courir dans la nuit", null, "Comme pour couler" }, extras!.Translations);
        Assert.Equal(new string?[] { "Yoru ni kakeru", null, "Shizumu yō ni" }, extras.Romanized);
        Assert.Equal("ja", extras.SourceLanguage);
        Assert.DoesNotContain("%0A%0A", handler.Requests[0].RequestUri!.AbsoluteUri); // the empty line is not sent

        // Cached: no new request after a restart.
        var again = await Service(new FakeHandler(_ => throw new InvalidOperationException("no network"))).GetAsync("t1", Lyrics(), "fr");
        Assert.Equal("Comme pour couler", again!.Translations[2]);
    }

    [Fact]
    public async Task Same_language_shows_no_translation()
    {
        var english = """[[["Hello\n","Hello\n",null,null,1],["World","World",null,null,1]],null,"en"]""";
        var lyrics = TrackLyrics.FromLrc("[00:01.00]Hello\n[00:02.00]World", null);
        var extras = await Service(new FakeHandler(_ => (HttpStatusCode.OK, english))).GetAsync("t2", lyrics, "en");
        Assert.False(extras!.HasTranslations);
        Assert.False(extras.HasRomanized);
    }

    [Fact]
    public async Task Unreachable_service_returns_null()
    {
        var extras = await Service(new FakeHandler(_ => (HttpStatusCode.TooManyRequests, ""))).GetAsync("t3", Lyrics(), "fr");
        Assert.Null(extras);
    }
}
