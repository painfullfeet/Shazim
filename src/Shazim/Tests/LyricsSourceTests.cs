using System.Net;
using Shazim.Core.Services;
using Shazim.Core.Lyrics;
using Shazim.Core.Models;
using Xunit;

namespace Shazim.Tests;

/// <summary>"Wrong lyrics?": the next source is tried and remembered.</summary>
public class LyricsSourceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shazim-lyrics-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static readonly Track Song = new() { Id = "t1", Artist = "Stromae", Title = "Alors on danse", DurationMs = 206_000 };

    private static FakeHandler Everywhere(bool netEase = true) => new(req =>
    {
        var url = req.RequestUri!.ToString();
        if (url.Contains("lrclib.net/api/get")) return (HttpStatusCode.OK, """{"trackName":"Alors on danse","artistName":"Stromae","syncedLyrics":"[00:01.00]from lrclib"}""");
        if (url.Contains("music.163.com/api/search"))
            return netEase
                ? (HttpStatusCode.OK, """{"result":{"songs":[{"id":42,"name":"Alors on danse","artists":[{"name":"Stromae"}]}]}}""")
                : (HttpStatusCode.OK, """{"result":{"songs":[]}}""");
        if (url.Contains("music.163.com/api/song/lyric")) return (HttpStatusCode.OK, """{"lrc":{"lyric":"[00:02.00]from netease"}}""");
        if (url.Contains("lyrics.ovh")) return (HttpStatusCode.OK, """{"lyrics":"from ovh"}""");
        return (HttpStatusCode.NotFound, "");
    });

    private LyricsService Service(FakeHandler handler) =>
        new(new FakeHttpFactory(handler), NullLogger<LyricsService>.Instance, _dir);

    [Fact]
    public async Task Wrong_lyrics_moves_to_the_next_source_and_remembers_it()
    {
        var service = Service(Everywhere());
        var first = await service.GetAsync(Song);
        Assert.Equal("LRCLIB", first!.Source);

        var other = await service.TryAnotherSourceAsync(Song, first.Source);
        Assert.Equal("NetEase", other!.Source);
        Assert.Equal("from netease", other.Lines[0].Text);

        // Still the chosen lyrics after a restart.
        var again = await Service(Everywhere()).GetAsync(Song);
        Assert.Equal("NetEase", again!.Source);

        var third = await service.TryAnotherSourceAsync(Song, "NetEase");
        Assert.Equal("lyrics.ovh", third!.Source);
        Assert.False(third.IsSynced);
    }

    [Fact]
    public async Task Source_without_lyrics_is_skipped()
    {
        var service = Service(Everywhere(netEase: false));
        var other = await service.TryAnotherSourceAsync(Song, "LRCLIB");
        Assert.Equal("lyrics.ovh", other!.Source);
    }

    [Fact]
    public async Task Nothing_else_found_keeps_the_current_lyrics()
    {
        var service = Service(new FakeHandler(_ => (HttpStatusCode.NotFound, "")));
        Assert.Null(await service.TryAnotherSourceAsync(Song, "LRCLIB"));
    }
}
