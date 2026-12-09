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
