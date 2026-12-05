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
        var args = YtDlpService.Args("OPf0YbXqDm0");
        Assert.Contains("-g", args);
        Assert.Contains("--no-cache-dir", args);
        Assert.Contains("--no-config", args);
        Assert.Equal("https://www.youtube.com/watch?v=OPf0YbXqDm0", args[^1]);
        Assert.Equal("--", args[^2]);
    }
}
