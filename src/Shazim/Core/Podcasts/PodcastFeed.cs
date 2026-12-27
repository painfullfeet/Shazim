using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Shazim.Core.Podcasts;

/// <summary>Reads what podcasts publish: their RSS feed, and OPML lists of podcasts (import and export).</summary>
public static partial class PodcastFeed
{
    /// <summary>What a feed says: the show's own details, and its episodes from the newest to the oldest.</summary>
    public sealed record Content(string Title, string Author, string ArtworkUrl, string Description, List<PodcastEpisode> Episodes);

    // Feeds come from anyone: no DTD (entity bombs), nothing fetched from outside, a size limit.
    private static XmlReaderSettings Settings => new()
    {
        Async = true, DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CheckCharacters = false,
        IgnoreComments = true, IgnoreProcessingInstructions = true, MaxCharactersInDocument = 100_000_000,
    };

    /// <summary>
    /// Reads a feed item by item (some hold thousands of episodes). A feed cut or broken half-way gives the episodes
    /// read so far; <paramref name="max"/> stops after that many.
    /// </summary>
    public static async Task<Content> ReadAsync(Stream stream, string feedUrl, int max = int.MaxValue, CancellationToken ct = default)
    {
        string title = "", author = "", art = "", description = "";
        var episodes = new List<PodcastEpisode>();
        try
        {
            using var reader = XmlReader.Create(stream, Settings);
            bool more = await reader.ReadAsync().ConfigureAwait(false);
            while (more && episodes.Count < max)
            {
                ct.ThrowIfCancellationRequested();
                // rss > channel > (title, image, item...): everything of interest is at depth 2.
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != 2) { more = await reader.ReadAsync().ConfigureAwait(false); continue; }
                var e = (XElement)await XNode.ReadFromAsync(reader, ct).ConfigureAwait(false); // moves to the next node
                more = !reader.EOF;
                switch (e.Name.LocalName)
                {
                    case "item": if (Episode(e, feedUrl) is { } ep) episodes.Add(ep); break;
                    case "title" when title.Length == 0: title = e.Value.Trim(); break;
                    case "author" when author.Length == 0: author = e.Value.Trim(); break;
                    case "description" or "summary" when description.Length == 0: description = PlainText(e.Value); break;
                    case "image" when art.Length == 0: art = Web((string?)e.Attribute("href") ?? Child(e, "url")); break;
                }
            }
        }
        catch (XmlException) when (episodes.Count > 0) { }
        return new(title, author, art, description, episodes.OrderByDescending(e => e.PublishedUtc).ToList());
    }

    private static PodcastEpisode? Episode(XElement item, string feedUrl)
    {
        var enclosure = item.Elements().FirstOrDefault(x => x.Name.LocalName == "enclosure" && Web((string?)x.Attribute("url")).Length > 0);
        if (enclosure == null) return null; // an article, or an episode for paying listeners only
        var audio = Web((string?)enclosure.Attribute("url"));
        var guid = Child(item, "guid");
        var image = item.Elements().FirstOrDefault(x => x.Name.LocalName == "image");
        var text = new[] { "encoded", "description", "summary" }.Select(n => Child(item, n)).OrderByDescending(s => s.Length).First();
        return new PodcastEpisode
        {
            Id = EpisodeId(feedUrl, guid.Length > 0 ? guid : audio),
            Title = WebUtility.HtmlDecode(Child(item, "title")),
            AudioUrl = audio,
            PublishedUtc = Date(Child(item, "pubDate")),
            DurationSeconds = Seconds(Child(item, "duration")),
            Description = PlainText(text),
            ArtworkUrl = Web((string?)image?.Attribute("href")),
        };
    }

    private static string Child(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim() ?? "";

    /// <summary>The address when it is a web one, else "": a feed must not make the app open a local file or a share.</summary>
    internal static string Web(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.Host.Length > 0 ? u.AbsoluteUri : "";

    /// <summary>The same for the same episode on every device: progress and downloads are filed under it.</summary>
    internal static string EpisodeId(string feedUrl, string guid) =>
        PodcastService.TrackPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(feedUrl + "\n" + guid)))[..24].ToLowerInvariant();

    /// <summary>"3723", "62:03" or "1:02:03" in seconds (0 when missing or unreadable).</summary>
    public static int Seconds(string text)
    {
        double total = 0;
        foreach (var part in text.Split(':'))
        {
            if (!double.TryParse(part.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) return 0;
            total = total * 60 + n;
        }
        return total is > 0 and < 360_000 ? (int)total : 0;
    }

    /// <summary>"Sat, 26 Dec 2026 17:17:00 GMT" and its variants. The day's name is ignored: some feeds get it wrong.</summary>
    public static DateTime Date(string text)
    {
        text = text[(text.IndexOf(',') + 1)..].Trim();
        foreach (var (zone, offset) in Zones)
            if (text.EndsWith(" " + zone, StringComparison.OrdinalIgnoreCase)) text = text[..^zone.Length] + offset;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.UtcDateTime : DateTime.MinValue;
    }

    private static readonly (string, string)[] Zones =
    {
        ("UTC", "+00:00"), ("UT", "+00:00"), ("EST", "-05:00"), ("EDT", "-04:00"), ("CST", "-06:00"), ("CDT", "-05:00"),
        ("MST", "-07:00"), ("MDT", "-06:00"), ("PST", "-08:00"), ("PDT", "-07:00"), ("CET", "+01:00"), ("CEST", "+02:00"),
    };

    /// <summary>A description without its HTML, 2,000 characters at most.</summary>
    public static string PlainText(string html)
    {
        if (html.Length > 20_000) html = html[..20_000];
        var text = Tags().Replace(LineEnds().Replace(html, "\n"), "");
        text = WebUtility.HtmlDecode(text).Replace('\u00A0', ' ').Replace("\r", "").Replace("**", ""); // some write Markdown
        text = BlankLines().Replace(text, "\n\n").Trim();
        return text.Length > 2000 ? text[..1999].TrimEnd() + "…" : text;
    }

    [GeneratedRegex(@"<br[^>]*>|</p>|</li>|</div>", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)] private static partial Regex LineEnds();
    [GeneratedRegex("<[^>]*>", RegexOptions.NonBacktracking)] private static partial Regex Tags();
    [GeneratedRegex(@"[ \t]*\n\s*\n\s*", RegexOptions.NonBacktracking)] private static partial Regex BlankLines();

    // ===== OPML, the format every podcast app reads =====

    public static string ToOpml(IEnumerable<PodcastShow> shows) =>
        new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("opml", new XAttribute("version", "2.0"),
            new XElement("head", new XElement("title", "Podcasts")),
            new XElement("body", shows.Where(s => s.FeedUrl.Length > 0).Select(s =>
                new XElement("outline", new XAttribute("type", "rss"), new XAttribute("text", s.Title), new XAttribute("title", s.Title), new XAttribute("xmlUrl", s.FeedUrl))))))
        is var doc ? doc.Declaration + "\n" + doc : "";

    /// <summary>The podcasts of an OPML file. Throws <see cref="XmlException"/> when it is not one.</summary>
    public static List<PodcastShow> FromOpml(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text.TrimStart('\uFEFF', ' ', '\r', '\n')), Settings);
        var doc = XDocument.Load(reader);
        if (doc.Root?.Name.LocalName != "opml") throw new XmlException("Not an OPML file");
        return doc.Descendants().Where(e => e.Name.LocalName == "outline")
            .Select(e => new PodcastShow
            {
                Title = (string?)e.Attribute("title") ?? (string?)e.Attribute("text") ?? "",
                FeedUrl = Web((string?)e.Attribute("xmlUrl") ?? (string?)e.Attribute("xmlurl")),
            })
            .Where(s => s.FeedUrl.Length > 0).DistinctBy(s => s.FeedUrl).ToList();
    }
}
