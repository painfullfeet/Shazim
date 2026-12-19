namespace Shazim.Core.Video;

/// <summary>
/// Builds a YouTube link that opens a list of videos as a temporary playlist, without any account:
/// https://www.youtube.com/watch_videos?video_ids=a,b,c. YouTube takes up to 50 videos per link,
/// so longer lists are split into several links. On YouTube, the user can save it to their account.
/// </summary>
public static class YouTubePlaylistLink
{
    public const int MaxPerLink = 50;

    /// <summary>The links for these video ids, in order, without duplicates or invalid ids.</summary>
    public static IReadOnlyList<string> Build(IEnumerable<string?> videoIds)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in videoIds)
            if (YouTubeVideoService.IsVideoId(id) && seen.Add(id!)) ids.Add(id!);
        return ids.Chunk(MaxPerLink).Select(c => "https://www.youtube.com/watch_videos?video_ids=" + string.Join(",", c)).ToList();
    }

    /// <summary>The video to use for a track: the one the user picked, otherwise the first found.</summary>
    public static string? PickId(VideoLookup? lookup) =>
        lookup == null ? null
        : YouTubeVideoService.IsVideoId(lookup.ChosenId) ? lookup.ChosenId
        : lookup.Candidates.Select(c => c.Id).FirstOrDefault(YouTubeVideoService.IsVideoId);
}
