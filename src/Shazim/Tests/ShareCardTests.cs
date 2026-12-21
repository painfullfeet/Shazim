using Shazim.Core.Lyrics;
using Shazim.Core.Models;
using Shazim.Core.Social;
using Xunit;

namespace Shazim.Tests;

public class ShareCardTests
{
    private static TrackLyrics L(params string[] lines) => new()
    {
        IsSynced = true,
        Lines = lines.Select((t, i) => new LyricLine(TimeSpan.FromSeconds(i * 4), t)).ToList(),
    };

    [Fact]
    public void PickLine_PrefersTheSungLine()
    {
        var lyrics = L("Première ligne ici", "Le refrain qui revient", "Le refrain qui revient");
        Assert.Equal("Première ligne ici", ShareCardText.PickLine(lyrics, 0));
    }

    [Fact]
    public void PickLine_FallsBackToTheMostRepeatedLine()
    {
        var lyrics = L("Couplet un", "Alors on danse", "Couplet deux", "Alors on danse!", "♪");
        Assert.Equal("Alors on danse", ShareCardText.PickLine(lyrics, -1));
    }

    [Fact]
    public void PickLine_SkipsNonWordsAndNotes()
    {
        var lyrics = L("♪", "(Instrumental)", "Oh", "Voici enfin des mots");
        Assert.Equal("Voici enfin des mots", ShareCardText.PickLine(lyrics, 0));
        Assert.Null(ShareCardText.PickLine(L("♪", "(Intro)"), -1));
        Assert.Null(ShareCardText.PickLine(null, 0));
    }

    [Fact]
    public void Fit_CutsAtAWordWithEllipsis()
    {
        var text = string.Join(' ', Enumerable.Repeat("parole", 40));
        var fit = ShareCardText.Fit(text);
        Assert.True(fit.Length <= ShareCardText.MaxQuote);
        Assert.EndsWith("parole…", fit);
        Assert.Equal("court  texte".Replace("  ", " "), ShareCardText.Fit("  court   texte "));
    }

    [Fact]
    public void FileName_RemovesForbiddenCharacters()
    {
        var name = ShareCardText.FileName(new Track { Artist = "AC/DC", Title = "What? <Live>: \"Paris\"" });
        Assert.Equal("AC_DC - What_ _Live__ _Paris_.png", name);
        Assert.Equal("Shazim.png", ShareCardText.FileName(new Track()));
    }
}
