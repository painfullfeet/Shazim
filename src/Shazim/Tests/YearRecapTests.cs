using Shazim.Core.Models;
using Shazim.Core.Player;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class YearRecapTests
{
    private static Track T(string id, string artist, string genre = "Pop") => new() { Id = id, Title = "Titre " + id, Artist = artist, Genre = genre };
    private static Detection D(string id, DateTime local, string app = "") => new() { TrackId = id, DetectedAt = local.ToUniversalTime(), SourceApp = app };

    [Fact]
    public void Counts_tops_and_moments_of_the_year()
    {
        var tracks = new[] { T("a", "Stromae"), T("b", "Angèle", "Électro"), T("c", "stromae") }.ToDictionary(t => t.Id);
        var detections = new[]
        {
            D("a", new DateTime(2025, 12, 31, 23, 0, 0)),            // last year
            D("a", new DateTime(2026, 3, 2, 22, 10, 0), "Discord"),
            D("a", new DateTime(2026, 3, 5, 22, 40, 0), "Discord"),
            D("b", new DateTime(2026, 7, 14, 15, 0, 0), "Google Chrome"),
            D("c", new DateTime(2026, 3, 9, 9, 0, 0)),
        };
        var listens = new[]
        {
            new Listen("a", "Stromae", "Titre a", "", "youtube", 600, new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc)),
            new Listen("a", "Stromae", "Titre a", "", "youtube", 900, new DateTime(2025, 5, 1, 12, 0, 0, DateTimeKind.Utc)),
        };
        var r = YearRecap.Compute(2026, detections, tracks, listens);

        Assert.Equal(4, r.ShazamCount);
        Assert.Equal(3, r.SongCount);
        Assert.Equal(2, r.ArtistCount);
        Assert.Equal(10, r.ListenMinutes);
        Assert.Equal("a", r.TopTracks[0].Track.Id);
        Assert.Equal(2, r.TopTracks[0].Count);
        Assert.Equal(new NamedCount("Stromae", 3), r.TopArtists[0]);
        Assert.Equal("Pop", r.TopGenre);
        Assert.Equal("Discord", r.TopApp);
        Assert.Equal(3, r.BusiestMonth);
        Assert.Equal(22, r.FavoriteHour);
        Assert.Equal("a", r.FirstOfYear!.TrackId);
    }

    [Fact]
    public void Empty_year_and_default_year()
    {
        var r = YearRecap.Compute(2026, Array.Empty<Detection>(), new Dictionary<string, Track>(), Array.Empty<Listen>());
        Assert.True(r.IsEmpty);
        Assert.Equal(0, r.BusiestMonth);
        Assert.Equal(2025, YearRecap.DefaultYear(new DateTime(2026, 1, 5)));
        Assert.Equal(2026, YearRecap.DefaultYear(new DateTime(2026, 12, 19)));
    }
}
