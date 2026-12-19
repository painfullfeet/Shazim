using Shazim.Core.Video;
using Xunit;

namespace Shazim.Tests;

public class YouTubePlaylistLinkTests
{
    private static string Id(int i) => i.ToString("D11");

    [Fact]
    public void Build_JoinsIdsInOrder()
    {
        var links = YouTubePlaylistLink.Build(new[] { "dQw4w9WgXcQ", "kJQP7kiw5Fk" });
        Assert.Equal(new[] { "https://www.youtube.com/watch_videos?video_ids=dQw4w9WgXcQ,kJQP7kiw5Fk" }, links);
    }

    [Fact]
    public void Build_SkipsInvalidAndDuplicateIds()
    {
        var links = YouTubePlaylistLink.Build(new[] { "dQw4w9WgXcQ", null, "bad", "dQw4w9WgXcQ", "a,b&c=d-xyz" });
        Assert.Equal(new[] { "https://www.youtube.com/watch_videos?video_ids=dQw4w9WgXcQ" }, links);
    }

    [Fact]
    public void Build_SplitsEveryFiftyVideos()
    {
        var links = YouTubePlaylistLink.Build(Enumerable.Range(0, 120).Select(Id));
        Assert.Equal(3, links.Count);
        Assert.Equal(50, links[0].Split('=')[1].Split(',').Length);
        Assert.Equal(20, links[2].Split('=')[1].Split(',').Length);
        Assert.StartsWith("https://www.youtube.com/watch_videos?video_ids=" + Id(100), links[2]);
    }

    [Fact]
    public void Build_EmptyGivesNoLink() => Assert.Empty(YouTubePlaylistLink.Build(Array.Empty<string>()));

    [Fact]
    public void PickId_PrefersTheUsersChoice()
    {
        var lookup = new VideoLookup { Candidates = { new VideoCandidate { Id = "dQw4w9WgXcQ" }, new VideoCandidate { Id = "kJQP7kiw5Fk" } }, ChosenId = "kJQP7kiw5Fk" };
        Assert.Equal("kJQP7kiw5Fk", YouTubePlaylistLink.PickId(lookup));
        lookup.ChosenId = null;
        Assert.Equal("dQw4w9WgXcQ", YouTubePlaylistLink.PickId(lookup));
        Assert.Null(YouTubePlaylistLink.PickId(null));
        Assert.Null(YouTubePlaylistLink.PickId(new VideoLookup()));
    }
}
