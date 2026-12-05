using Shazim.Core.Video;
using Xunit;

namespace Shazim.Tests;

public class YtDlpTests
{
    [Fact]
    public void ExpectedHash_FindsTheZipLine()
    {
        var sums = "aaaa  yt-dlp.exe\n" + new string('c', 64) + "  yt-dlp_win.zip\n" + new string('d', 64) + "  yt-dlp_win_x86.zip\n";
        Assert.Equal(new string('c', 64), YtDlpService.ExpectedHash(sums, "yt-dlp_win.zip"));
        Assert.Null(YtDlpService.ExpectedHash(sums, "missing.zip"));
    }

    [Fact]
    public void ParseUrl_TakesTheFirstHttpsLine()
    {
        Assert.Equal("https://rr1.googlevideo.com/videoplayback?expire=1796386194&itag=140",
            YtDlpService.ParseUrl("WARNING: x\nhttps://rr1.googlevideo.com/videoplayback?expire=1796386194&itag=140\n"));
        Assert.Null(YtDlpService.ParseUrl("ERROR: Video unavailable"));
    }

    [Fact]
    public void ExpiresAt_ReadsYouTubesExpiry()
    {
        var at = YtDlpService.ExpiresAt("https://x.googlevideo.com/videoplayback?expire=1796386194&itag=140");
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796386194).UtcDateTime.AddMinutes(-15), at);
    }

    [Fact]
    public void Args_AskOnlyForTheAddressWithoutCache()
    {
        var args = YtDlpService.Args("ytsearch1:Daft Punk - Get Lucky");
        Assert.Contains("urls", args);
        Assert.DoesNotContain("--download-archive", args);
        Assert.Contains("--no-cache-dir", args);
        Assert.Contains("--no-config", args);
        Assert.Equal("ytsearch1:Daft Punk - Get Lucky", args[^1]);
        Assert.Equal("--", args[^2]);
    }

    [Fact]
    public void Parse_ReadsIdDurationAndAddress()
    {
        var s = YtDlpService.Parse("5NV6Rdv1a3I\n249\nhttps://rr3.googlevideo.com/videoplayback?expire=1796523579&itag=140\n");
        Assert.NotNull(s);
        Assert.Equal("5NV6Rdv1a3I", s!.VideoId);
        Assert.Equal(249, s.Duration);
        Assert.StartsWith("https://rr3.googlevideo.com/", s.Url);
        Assert.Null(YtDlpService.Parse("ERROR: no results"));
    }

    [Fact]
    public void SearchQuery_UsesMainArtistAndCleanTitle()
    {
        Assert.Equal("Dua Lipa - Levitating", YtDlpService.SearchQuery("Dua Lipa", "Levitating (feat. DaBaby)"));
    }
}
