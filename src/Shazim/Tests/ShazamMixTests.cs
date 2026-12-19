using Shazim.Core.Library;
using Shazim.Core.Models;
using Xunit;

namespace Shazim.Tests;

public class ShazamMixTests
{
    private static readonly DateTime Night = new(2026, 12, 19, 23, 30, 0, DateTimeKind.Local);

    private static Track T(string id) => new() { Id = id, Title = "Titre " + id, Artist = "Artiste " + id };
    private static Detection D(string id, DateTime local) => new() { TrackId = id, DetectedAt = local.ToUniversalTime() };

    [Fact]
    public void Songs_of_the_period_in_order_found_each_once()
    {
        var tracks = new[] { T("a"), T("b"), T("c") }.ToDictionary(t => t.Id);
        var detections = new[]
        {
            D("c", Night.AddHours(-1)),
            D("a", Night.AddHours(-2)),
            D("c", Night.AddMinutes(-5)),
            D("b", Night.AddDays(-3)),     // before the period
            D("gone", Night.AddMinutes(-1)) // deleted from the library
        };
        var mix = ShazamMix.Build(detections, tracks, ShazamMix.Start("night", Night));
        Assert.Equal(new[] { "a", "c" }, mix.Select(t => t.Id));
    }

    [Theory]
    [InlineData(23, "2026-12-19 18:00")]
    [InlineData(2, "2026-12-18 18:00")]
    public void Night_starts_the_evening_before_in_the_early_morning(int hour, string expected)
    {
        var now = new DateTime(2026, 12, 19, hour, 0, 0, DateTimeKind.Local);
        Assert.Equal(DateTime.Parse(expected), ShazamMix.Start("night", now));
    }

    [Fact]
    public void Week_covers_seven_days()
    {
        Assert.Equal(new DateTime(2026, 12, 13), ShazamMix.Start("week", Night));
        Assert.Equal(new DateTime(2026, 12, 19), ShazamMix.Start("today", Night));
    }
}
