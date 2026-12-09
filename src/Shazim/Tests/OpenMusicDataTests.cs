using System.Text.Json;
using Shazim.Core.Radio;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class OpenMusicDataTests
{
    [Fact]
    public void PickRecording_SameArtistEarliest()
    {
        using var doc = JsonDocument.Parse("""
        {"recordings":[
          {"id":"b","first-release-date":"2001-03-12","artist-credit":[{"name":"Daft Punk"}]},
          {"id":"a","first-release-date":"2000-11-13","artist-credit":[{"name":"Daft Punk"}]},
          {"id":"c","first-release-date":"1999-01-01","artist-credit":[{"name":"Cover Band"}]}]}
        """);
        Assert.Equal(("a", "2000-11-13"), MusicBrainzService.PickRecording(doc.RootElement, "Daft Punk"));
    }

    [Fact]
    public void ParseRecording_CreditsAndOriginalRelease()
    {
        using var doc = JsonDocument.Parse("""
        {"first-release-date":"2000-11-13",
         "releases":[{"title":"Discovery","date":"2001-03-12"},{"title":"One More Time","date":"2000-11-13"}],
         "relations":[
           {"type":"producer","artist":{"name":"Thomas Bangalter"}},
           {"type":"vocal","artist":{"name":"Romanthony"}},
           {"type":"performance","work":{"title":"One More Time","relations":[{"type":"composer","artist":{"name":"Anthony Moore"}}]}}]}
        """);
        var f = MusicBrainzService.ParseRecording(doc.RootElement, "id", null);
        Assert.Equal("2000-11-13", f.FirstRelease);
        Assert.Equal("One More Time", f.OriginalRelease);
        Assert.Contains(f.Credits, c => c.Key == "producer" && c.Value == "Thomas Bangalter");
        Assert.Contains(f.Credits, c => c.Key == "composer" && c.Value == "Anthony Moore");
    }

    [Fact]
    public void ParseSimilar_WithoutTheArtistItself()
    {
        using var doc = JsonDocument.Parse("""
        {"x":[{"similar_artist_name":"Daft Punk"},{"similar_artist_name":"MGMT"},{"similar_artist_name":"Justice"},{"similar_artist_name":"mgmt"}]}
        """);
        Assert.Equal(new[] { "MGMT", "Justice" }, MusicBrainzService.ParseSimilar(doc.RootElement, "Daft Punk"));
    }

    [Fact]
    public void Yrc_ParsesWordTimingsAndSkipsCredits()
    {
        var yrc = "{\"t\":0,\"c\":[{\"tx\":\"作词: \"}]}\n[30260,2040](30260,480,0)One (30740,480,0)more (31220,1080,0)time\n[45920,1770](45920,480,0)One (46400,450,0)more (46850,840,0)time";
        var lines = Shazim.Core.Lyrics.YrcParser.Parse(yrc);
        Assert.Equal(2, lines.Count);
        Assert.Equal("One more time", lines[0].Text);
        Assert.Equal(TimeSpan.FromMilliseconds(30740), lines[0].Words![1].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(32300), lines[0].End);
        var l = Shazim.Core.Lyrics.TrackLyrics.FromLrc(null, null, words: yrc);
        Assert.True(l.IsSynced && l.HasWords);
        Assert.Equal(1, l.IndexAt(TimeSpan.FromSeconds(46)));
    }

    [Fact]
    public void Playable_KeepsPlainMp3AacStreams()
    {
        var list = RadioService.Playable(new[]
        {
            new RadioStation { Id = "1", Name = "Good", Url = "https://x.fr/live.mp3", Codec = "MP3", Bitrate = 128 },
            new RadioStation { Id = "2", Name = "Good", Url = "https://x.fr/live64.mp3", Codec = "MP3", Bitrate = 64 },
            new RadioStation { Id = "3", Name = "Hls", Url = "https://x.fr/index.m3u8", Codec = "AAC", Hls = 1 },
            new RadioStation { Id = "4", Name = "Ogg", Url = "https://x.fr/live.ogg", Codec = "OGG" },
            new RadioStation { Id = "5", Name = "Broken", Url = "https://x.fr/a.aac", Codec = "AAC", LastCheckOk = 0 },
        });
        Assert.Single(list);
        Assert.Equal("1", list[0].Id);
        Assert.True(RadioService.IsRadio(list[0].ToTrack()));
    }
}
