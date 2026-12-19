using Shazim.Core.Models;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

/// <summary>Shazams sorted by the app that played the song (Discord, Chrome…).</summary>
public class SourceAppsTests
{
    private static Detection D(string track, string app = "", string device = "Haut-parleurs", string kind = "pc") =>
        new() { TrackId = track, SourceApp = app, AudioDevice = device, SourceKind = kind };

    [Fact]
    public void Stored_app_wins_then_the_old_label_is_read()
    {
        Assert.Equal("Discord", SourceApps.Of(D("a", app: "Discord", device: "Discord · Haut-parleurs")));
        Assert.Equal("Google Chrome", SourceApps.Of(D("a", device: "Google Chrome · Haut-parleurs")));
        Assert.Equal("", SourceApps.Of(D("a", device: "Haut-parleurs")));
        Assert.Equal("", SourceApps.Of(D("a", device: "Micro · USB", kind: "mic")));
    }

    [Fact]
    public void Apps_are_counted_most_used_first_and_filter_tracks()
    {
        var detections = new[]
        {
            D("a", "Discord"), D("b", "discord"), D("c", "VLC"), D("a", device: "Spotify · Casque"), D("d")
        };
        var counts = SourceApps.Count(detections);
        Assert.Equal(new[] { ("Discord", 2), ("Spotify", 1), ("VLC", 1) }, counts);
        Assert.Equal(new HashSet<string> { "a", "b" }, SourceApps.TracksIn(detections, "Discord"));
    }

    [Fact]
    public async Task The_app_is_saved_with_the_detection()
    {
        var (library, _, _) = TestDb.Create();
        await library.AddTrackAsync(TestDb.Track("a", "Alpha", "One"));
        await library.RecordDetectionAsync("a", 1, "Discord · Haut-parleurs", isAuto: true, "pc", "Discord");
        var d = (await library.GetTrackHistoryAsync("a")).Single();
        Assert.Equal("Discord", d.SourceApp);
        Assert.Equal("Discord", (await library.GetStatsAsync(DateTime.Now)).TopApps.Single().Name);
    }
}
