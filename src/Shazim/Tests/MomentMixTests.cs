using Shazim.Core.Library;
using Shazim.Core.Models;
using Xunit;

namespace Shazim.Tests;

public class MomentMixTests
{
    private static Track T(string id) => new() { Id = id, Artist = "Artiste " + id, Title = "Titre " + id };
    private static Detection D(string id, DateTime local) => new() { TrackId = id, DetectedAt = local.ToUniversalTime() };

    [Fact]
    public void HoursApart_WrapsAroundMidnight()
    {
        Assert.Equal(2, ShazamMix.HoursApart(new DateTime(2026, 1, 1, 23, 0, 0), new DateTime(2026, 1, 2, 1, 0, 0)), 3);
        Assert.Equal(6, ShazamMix.HoursApart(new DateTime(2026, 1, 1, 9, 0, 0), new DateTime(2026, 1, 1, 15, 0, 0)), 3);
    }

    [Fact]
    public void PartOfDay_AndWeekend()
    {
        Assert.Equal("morning", ShazamMix.PartOfDay(new DateTime(2026, 1, 1, 7, 0, 0)));
        Assert.Equal("night", ShazamMix.PartOfDay(new DateTime(2026, 1, 1, 2, 0, 0)));
        Assert.True(ShazamMix.IsWeekend(new DateTime(2026, 12, 19))); // a Saturday
    }

    [Fact]
    public void ForMoment_KeepsSongsHeardAroundThisHour_MostHeardFirst()
    {
        var now = new DateTime(2026, 12, 16, 22, 0, 0, DateTimeKind.Local); // Wednesday 22 h
        var tracks = new[] { "a", "b", "c", "m" }.ToDictionary(x => x, T);
        var detections = new List<Detection>
        {
            D("a", now.AddDays(-1).AddHours(-1)), D("a", now.AddDays(-2)), D("a", now.AddDays(-7).AddHours(1)),
            D("b", now.AddDays(-1).AddHours(0.5)),
            D("m", now.AddDays(-1).AddHours(-12)), D("m", now.AddDays(-2).AddHours(-12)), // mornings
            D("c", now.AddDays(-400)), // too old
        };
        var mix = ShazamMix.ForMoment(detections, tracks, now);
        Assert.Equal(new[] { "a", "b" }, mix.Select(t => t.Id));
    }

    [Fact]
    public void ForMoment_EmptyWhenNothingAroundThisHour()
    {
        var now = new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Local);
        var tracks = new Dictionary<string, Track> { ["a"] = T("a") };
        Assert.Empty(ShazamMix.ForMoment(new[] { D("a", now.AddHours(-6)) }, tracks, now));
    }
}
