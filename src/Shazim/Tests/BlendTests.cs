using Shazim.Core.Library;
using Shazim.Core.Models;
using Xunit;

namespace Shazim.Tests;

public class BlendTests
{
    private static Track T(string artist, string title, int count = 1, bool fav = false) =>
        new() { Id = Guid.NewGuid().ToString("N"), Artist = artist, Title = title, DetectionCount = count, IsFavorite = fav };

    [Fact]
    public void CommonSongsFirst_ThenTurns()
    {
        var mine = new[] { T("Stromae", "Papaoutai", 5), T("Angèle", "Flemme", 9), T("Daft Punk", "One More Time", 1) };
        var friend = new[] { T("Stromae", "Papaoutai (Radio Edit)", 1), T("Aya Nakamura", "Djadja", 1), T("PNL", "Au DD", 1) };
        var counts = new Dictionary<string, int> { [friend[1].Id] = 7 };
        var r = Blend.Build(mine, friend, counts);
        Assert.Equal(1, r.Common);
        Assert.Equal("Papaoutai", r.Tracks[0].Title);
        Assert.Equal(new[] { "Papaoutai", "Djadja", "Flemme", "Au DD", "One More Time" }, r.Tracks.Select(t => t.Title));
    }

    [Fact]
    public void RespectsMax_AndNoRepeats()
    {
        var mine = Enumerable.Range(0, 40).Select(i => T("A", "Song " + i)).ToList();
        var friend = Enumerable.Range(20, 40).Select(i => T("A", "Song " + i)).ToList();
        var r = Blend.Build(mine, friend, new Dictionary<string, int>(), max: 30);
        Assert.Equal(30, r.Tracks.Count);
        Assert.Equal(20, r.Common);
        Assert.Equal(30, r.Tracks.Select(PlaylistService.KeyOf).Distinct().Count());
    }

    [Fact]
    public void EmptyFriend_GivesMyFavourites()
    {
        var r = Blend.Build(new[] { T("A", "x", 1), T("B", "y", 1, fav: true) }, Array.Empty<Track>(), new Dictionary<string, int>());
        Assert.Equal("y", r.Tracks[0].Title);
        Assert.Equal(0, r.Common);
    }
}
