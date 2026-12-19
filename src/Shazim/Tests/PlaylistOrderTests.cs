using Shazim.Core.Library;
using Shazim.Core.Models;
using Xunit;

namespace Shazim.Tests;

public class PlaylistOrderTests
{
    private static Track T(string title) => new() { Id = title, Artist = "A", Title = title };

    [Fact]
    public void Smooth_ChainsCloseTempos_UnknownAtTheEnd()
    {
        var bpm = new Dictionary<string, double?> { ["a"] = 128, ["b"] = 90, ["c"] = 126, ["d"] = null, ["e"] = 95, ["f"] = 64 };
        var tracks = bpm.Keys.Select(T).ToList();
        var order = PlaylistOrder.Smooth(tracks, t => bpm[t.Title]).Select(t => t.Title).ToList();
        Assert.Equal("f", order[0]);             // slowest first
        Assert.Equal("d", order[^1]);            // no tempo: last
        Assert.Equal(new[] { "f", "a", "c", "e", "b", "d" }, order); // 64 is half of 128, so 128 then 126 follow
    }

    [Fact]
    public void Rising_SlowToFast()
    {
        var bpm = new Dictionary<string, double?> { ["a"] = 128, ["b"] = null, ["c"] = 90 };
        Assert.Equal(new[] { "c", "a", "b" }, PlaylistOrder.Rising(bpm.Keys.Select(T).ToList(), t => bpm[t.Title]).Select(t => t.Title));
    }

    [Fact]
    public void SetOrder_RefusesOtherSongs()
    {
        var file = Path.Combine(Path.GetTempPath(), "shazim-order-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new PlaylistService(file);
            var p = s.Create("x", new[] { T("one"), T("two") });
            s.SetOrder(p.Id, new[] { T("two"), T("three") });
            Assert.Equal(new[] { "one", "two" }, s.Get(p.Id)!.Tracks.Select(t => t.Title));
            s.SetOrder(p.Id, new[] { T("two"), T("one") });
            Assert.Equal(new[] { "two", "one" }, s.Get(p.Id)!.Tracks.Select(t => t.Title));
        }
        finally { File.Delete(file); }
    }
}
