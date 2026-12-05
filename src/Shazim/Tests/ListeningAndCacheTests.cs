using Shazim.Core.Player;
using Shazim.Core.Video;
using Xunit;

namespace Shazim.Tests;

public class ListeningAndCacheTests
{
    [Fact]
    public void Summarize_RanksBySecondsAndCountsTheWeek()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Local);
        var l = new List<Listen>
        {
            new("1", "Stromae", "Alors on danse", "", "YouTube", 200, now.AddDays(-1).ToUniversalTime()),
            new("1", "Stromae", "Alors on danse", "", "YouTube", 100, now.AddDays(-2).ToUniversalTime()),
            new("2", "Daft Punk & Pharrell", "Get Lucky", "", "FLAC", 240, now.AddDays(-20).ToUniversalTime()),
        };
        var s = ListeningLog.Summarize(l, now);
        Assert.Equal(540, s.TotalSeconds);
        Assert.Equal(300, s.WeekSeconds);
        Assert.Equal(2, s.DistinctTracks);
        Assert.Equal("Alors on danse", s.TopTracks[0].Name);
        Assert.Equal("Stromae", s.TopArtists[0].Name);
        Assert.Equal("Daft Punk", s.TopArtists[1].Name);
        Assert.Equal(14, s.LastDays.Count);
        Assert.Equal(200 / 60.0, s.LastDays[^2].Minutes, 3);
    }

    [Fact]
    public void ListeningLog_KeepsListensOfTenSecondsOrMore()
    {
        var file = Path.Combine(Path.GetTempPath(), "shazim-listen-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var log = new ListeningLog(file);
            log.Add(new Listen("1", "A", "B", "", "YouTube", 5, DateTime.UtcNow));
            log.Add(new Listen("1", "A", "B", "", "YouTube", 30, DateTime.UtcNow));
            Assert.Single(new ListeningLog(file).All());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void DownloadArgs_SkipPreviewsAndWriteNoExtraFiles()
    {
        var args = YtDlpService.DownloadArgs("scsearch8:Stromae - Alors on danse", @"C:\cache", soundCloud: true);
        Assert.Contains("--no-part", args);
        Assert.Contains("--no-cache-dir", args);
        Assert.Contains("duration>45 & duration<900", args);
        Assert.Contains(args, a => a.StartsWith(@"C:\cache\sc-", StringComparison.Ordinal));
        Assert.Equal("scsearch8:Stromae - Alors on danse", args[^1]);
    }

    [Fact]
    public void ParseDownload_NeedsAnExistingFile()
    {
        var f = Path.GetTempFileName();
        try
        {
            var d = YtDlpService.ParseDownload($"FGBhQbmPwH8\n321\n{f}\n");
            Assert.NotNull(d);
            Assert.Equal("FGBhQbmPwH8", d!.Id);
            Assert.Equal(321, d.Duration);
            Assert.Null(YtDlpService.ParseDownload("FGBhQbmPwH8\n321\nC:\\nope\\missing.m4a\n"));
        }
        finally { File.Delete(f); }
    }
}
