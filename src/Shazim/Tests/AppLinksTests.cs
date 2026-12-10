using Shazim.Core.Security;
using Xunit;

namespace Shazim.Tests;

public class AppLinksTests
{
    private static bool All(string _) => true;
    private static bool None(string _) => false;

    [Fact]
    public void ConvertsKnownPlatformsWhenTheAppIsInstalled()
    {
        Assert.Equal("spotify:track:4uLU6hMCjMI75M1A2tKUQC", AppLinks.ToApp("https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC", All));
        Assert.Equal("spotify:search:Daft%20Punk", AppLinks.ToApp("https://open.spotify.com/search/Daft%20Punk", All));
        Assert.Equal("deezer://www.deezer.com/track/3135553", AppLinks.ToApp("https://www.deezer.com/track/3135553", All));
        Assert.Null(AppLinks.ToApp("https://music.apple.com/fr/album/x/123?i=456", All)); // handled by the app: Apple Music, never a stray "music://" handler
        Assert.True(AppLinks.IsAppLink("music://music.apple.com/fr/album/x/123?i=456"));
    }

    [Fact]
    public void LeavesOtherLinksAndMissingApps()
    {
        Assert.Null(AppLinks.ToApp("https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC", None));
        Assert.Null(AppLinks.ToApp("https://evil.example/track/1", All));
        Assert.Null(AppLinks.ToApp("http://open.spotify.com/track/abcdef123", All));
        Assert.False(AppLinks.IsAppLink("music://evil.example/x"));
    }

    [Fact]
    public void FileBase_IsSafeForWindows()
    {
        var t = new Shazim.Core.Models.Track { Artist = "AC/DC", Title = "Highway to Hell?" };
        Assert.Equal("AC_DC - Highway to Hell_", Shazim.App.Services.MusicDownloadService.FileBase(t));
    }
}
