using Shazim.Core.Library;
using Xunit;

namespace Shazim.Tests;

public class PinTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "shazim-pins-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void Toggle_PinsNewestFirst_AndSurvivesReload()
    {
        var file = TempFile();
        try
        {
            var s = new PinService(file);
            Assert.True(s.Toggle("a"));
            Assert.True(s.Toggle("b"));
            Assert.Equal(new[] { "b", "a" }, s.Pinned());
            Assert.False(s.Toggle("a"));
            Assert.Equal(new[] { "b" }, new PinService(file).Pinned());
            Assert.True(new PinService(file).IsPinned("b"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Toggle_KeepsAtMostMaxPins()
    {
        var file = TempFile();
        try
        {
            var s = new PinService(file);
            for (int i = 0; i < PinService.MaxPins + 5; i++) s.Toggle("t" + i);
            var pins = s.Pinned();
            Assert.Equal(PinService.MaxPins, pins.Count);
            Assert.Equal("t" + (PinService.MaxPins + 4), pins[0]);
            Assert.DoesNotContain("t0", pins);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Toggle_IgnoresEmptyId()
    {
        var file = TempFile();
        try { Assert.False(new PinService(file).Toggle(" ")); Assert.False(File.Exists(file)); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void PinnedFirst_PutsPinsOnTopInPinOrder_RestUnchanged()
    {
        var items = new[] { "1", "2", "3", "4", "5" };
        var result = PinService.PinnedFirst(items, x => x, new[] { "4", "missing", "2" });
        Assert.Equal(new[] { "4", "2", "1", "3", "5" }, result);
        Assert.Equal(items, PinService.PinnedFirst(items, x => x, Array.Empty<string>()));
    }

    [Fact]
    public void BrokenFile_StartsEmpty()
    {
        var file = TempFile();
        try
        {
            File.WriteAllText(file, "{not json");
            Assert.Empty(new PinService(file).Pinned());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Playlists_PinnedComeFirst_AndFlagSurvivesReload()
    {
        var file = TempFile();
        try
        {
            var s = new PlaylistService(file);
            var old = s.Create("Ancienne");
            Thread.Sleep(5);
            s.Create("Récente");
            Assert.Equal("Récente", s.All()[0].Name);
            s.SetPinned(old.Id, true);
            var all = new PlaylistService(file).All();
            Assert.Equal("Ancienne", all[0].Name);
            Assert.True(all[0].Pinned);
            Assert.True(s.Get(old.Id)!.Pinned);
        }
        finally { File.Delete(file); }
    }
}
