using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class DiscoveryTests
{
    [Fact]
    public void Plan_FamiliarEndHasNoNewArtists_DiscoveryEndHasMostly()
    {
        Assert.Equal((3, 0, 0), SuggestionService.Plan(0));
        var mid = SuggestionService.Plan(0.5);
        Assert.True(mid.PerKnown > 0 && mid.PerRelated > 0 && mid.RelatedArtists > 0);
        var discovery = SuggestionService.Plan(1);
        Assert.Equal(0, discovery.PerKnown);
        Assert.Equal(3, discovery.PerRelated);
        Assert.Equal(12, discovery.RelatedArtists);
        Assert.Equal(SuggestionService.Plan(0.5), SuggestionService.Plan(double.NaN));
        Assert.Equal(SuggestionService.Plan(1), SuggestionService.Plan(7));
    }

    [Fact]
    public void IsBlocked_MatchesMainArtistAnyCase()
    {
        var blocked = new[] { "stromae" };
        Assert.True(SuggestionService.IsBlocked("Stromae", blocked));
        Assert.True(SuggestionService.IsBlocked("Stromae feat. Pomme", blocked));
        Assert.False(SuggestionService.IsBlocked("Angèle", blocked));
        Assert.False(SuggestionService.IsBlocked("Stromae", Array.Empty<string>()));
    }
}
