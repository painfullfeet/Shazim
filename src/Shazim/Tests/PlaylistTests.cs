using Shazim.Core.Library;
using Shazim.Core.Models;
using Xunit;

namespace Shazim.Tests;

public class PlaylistTests
{
    private static Track T(string artist, string title) => new() { Id = Guid.NewGuid().ToString("N"), Artist = artist, Title = title, DurationMs = 200_000 };

    [Fact]
    public void CreateAddMoveRemove_SurviveReload()
    {
        var file = Path.Combine(Path.GetTempPath(), "shazim-pl-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new PlaylistService(file);
            var p = s.Create("  Soirée   d'été  ");
            Assert.Equal("Soirée d'été", p.Name);
            Assert.True(s.Add(p.Id, T("Stromae", "Alors on danse")));
            Assert.False(s.Add(p.Id, T("Stromae", "Alors on danse (Radio Edit)"))); // same song
            Assert.True(s.Add(p.Id, T("Angèle", "Flemme")));
            s.Move(p.Id, 1, -1);
            var again = new PlaylistService(file).Get(p.Id)!;
            Assert.Equal(new[] { "Flemme", "Alors on danse" }, again.Tracks.Select(t => t.Title));
            s.RemoveAt(p.Id, 0);
            s.Rename(p.Id, "Chill");
            again = new PlaylistService(file).Get(p.Id)!;
            Assert.Equal("Chill", again.Name);
            Assert.Single(again.Tracks);
            s.Delete(p.Id);
            Assert.Empty(new PlaylistService(file).All());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void CleanName_NeverEmptyAndBounded()
    {
        Assert.Equal("Playlist", PlaylistService.CleanName("   "));
        Assert.Equal(PlaylistService.MaxNameLength, PlaylistService.CleanName(new string('a', 200)).Length);
    }
}
