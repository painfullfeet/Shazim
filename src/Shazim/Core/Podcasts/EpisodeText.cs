using System.Text.RegularExpressions;

namespace Shazim.Core.Podcasts;

/// <summary>Reads an episode's description: the gist without the promotion, and the links and chapters it holds.</summary>
public static partial class EpisodeText
{
    /// <summary>A piece of a description: a link when <see cref="Url"/> is set, a chapter when <see cref="Seconds"/> is.</summary>
    public sealed record Part(string Text, string? Url = null, int? Seconds = null);

    /// <summary>The description without its lines of links ("Follow us on…"), or all of it when nothing else remains.</summary>
    public static string Summary(string description)
    {
        var lines = description.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !Links().IsMatch(l) && !l.EndsWith(':'));
        var text = string.Join("\n", lines);
        return text.Length > 0 ? text : description;
    }

    /// <summary>Cuts a description into text, web links and chapter times (those that start a line, as "12:30 The guest").</summary>
    public static List<Part> Parts(string description)
    {
        var parts = new List<Part>();
        int at = 0;
        foreach (Match m in LinksAndTimes().Matches(description))
        {
            bool time = m.Groups["time"].Success;
            Capture found = time ? m.Groups["time"] : m;
            var text = time ? found.Value : found.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '"', '\'', '»');
            if (found.Index > at) parts.Add(new(description[at..found.Index]));
            parts.Add(time ? new(text, Seconds: PodcastFeed.Seconds(text)) : new(Scheme().Replace(text, "").TrimEnd('/'), Url: text.Contains("://") ? text : "https://" + text));
            at = found.Index + text.Length;
        }
        if (at < description.Length) parts.Add(new(description[at..]));
        return parts;
    }

    // "https://a.fr", "www.a.fr", or "a.fr/page": many write their links without the https.
    private const string Link = @"(?:https?://|\bwww\.|\b(?:[a-z0-9-]+\.)+[a-z]{2,}/)[^\s<>]+";
    [GeneratedRegex(Link, RegexOptions.IgnoreCase)] private static partial Regex Links();
    [GeneratedRegex(Link + @"|^[ \t\-–•*(\[]*(?<time>(?:\d{1,2}:)?\d{1,2}:[0-5]\d)(?![\d:])", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex LinksAndTimes();
    [GeneratedRegex(@"^(https?://)?(www\.)?", RegexOptions.IgnoreCase)] private static partial Regex Scheme();
}
