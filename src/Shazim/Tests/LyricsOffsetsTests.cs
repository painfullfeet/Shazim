using Shazim.Core.Lyrics;
using Shazim.Core.Models;
using Xunit;

namespace Shazim.Tests;

public class LyricsOffsetsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shazim-offsets-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(_dir, "lyrics-offsets.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static Track T(string artist, string title, string id = "x") => new() { Id = id, Artist = artist, Title = title };

    [Fact]
    public void Unknown_song_has_no_offset()
    {
        var offsets = new LyricsOffsets(File);
        Assert.Equal(0, offsets.Get(T("Stromae", "Alors on danse")));
        Assert.Equal(0, offsets.Get(null));
    }

    [Fact]
    public void Offset_is_remembered_after_a_restart()
    {
        new LyricsOffsets(File).Add(T("Stromae", "Alors on danse"), 0.5);
        new LyricsOffsets(File).Add(T("Stromae", "Alors on danse"), 0.5);
        Assert.Equal(1.0, new LyricsOffsets(File).Get(T("Stromae", "Alors on danse")));
    }

    [Fact]
    public void Same_song_from_another_source_shares_the_offset()
    {
        var offsets = new LyricsOffsets(File);
        offsets.Add(T("Daft Punk", "One More Time", id: "shazam-1"), -1.5);
        Assert.Equal(-1.5, offsets.Get(T("daft punk", "One More Time", id: "youtube-abc")));
        Assert.Equal(0, offsets.Get(T("Daft Punk", "Around the World")));
    }

    [Fact]
    public void Back_to_zero_forgets_the_song_and_offset_is_capped()
    {
        var offsets = new LyricsOffsets(File);
        var song = T("Angèle", "Balance ton quoi");
        offsets.Add(song, 0.5);
        offsets.Add(song, -0.5);
        Assert.DoesNotContain("balance", System.IO.File.ReadAllText(File));
        Assert.Equal(LyricsOffsets.Max, offsets.Add(song, 500));
        offsets.Reset(song);
        Assert.Equal(0, offsets.Get(song));
    }

    [Fact]
    public void Broken_file_is_ignored()
    {
        Directory.CreateDirectory(_dir);
        System.IO.File.WriteAllText(File, "{ not json");
        var offsets = new LyricsOffsets(File);
        Assert.Equal(0, offsets.Get(T("A", "B")));
        Assert.Equal(0.5, offsets.Add(T("A", "B"), 0.5));
    }
}
