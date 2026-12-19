using Shazim.Core.Lyrics;
using Shazim.Core.Models;

namespace Shazim.Core.Social;

/// <summary>Texts of the "share as an image" card: which lyric line to quote, and a safe file name.</summary>
public static class ShareCardText
{
    /// <summary>Longest quote on the card (characters); longer lines are cut at a word.</summary>
    public const int MaxQuote = 110;

    /// <summary>
    /// The line to quote: the one being sung when there is one, else the most repeated line (usually the chorus),
    /// else the first real line. Null when the song has no words.
    /// </summary>
    public static string? PickLine(TrackLyrics? lyrics, int currentIndex)
    {
        if (lyrics == null || lyrics.IsEmpty) return null;
        var lines = lyrics.Lines;
        if (currentIndex >= 0 && currentIndex < lines.Count && IsQuotable(lines[currentIndex].Text))
            return Fit(lines[currentIndex].Text);

        var best = lines.Select(l => l.Text.Trim())
                        .Where(IsQuotable)
                        .Select((text, order) => (text, order))
                        .GroupBy(x => Normalize(x.text))
                        .Select(g => (g.First().text, count: g.Count(), first: g.Min(x => x.order)))
                        .OrderByDescending(x => x.count)
                        .ThenByDescending(x => Math.Min(x.text.Length, 60)) // a full line rather than "Oh oh"
                        .ThenBy(x => x.first)
                        .FirstOrDefault();
        return best.text is { } t ? Fit(t) : null;
    }

    /// <summary>A line worth quoting: real words, not "♪" or "(Instrumental)".</summary>
    public static bool IsQuotable(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Count(char.IsLetter) < 4) return false;
        return !(t.StartsWith('(') && t.EndsWith(')')) && !(t.StartsWith('[') && t.EndsWith(']'));
    }

    /// <summary>Cuts a long line at the last space before <see cref="MaxQuote"/> and adds "…".</summary>
    public static string Fit(string text, int max = MaxQuote)
    {
        var t = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (t.Length <= max) return t;
        var cut = t.LastIndexOf(' ', max - 1);
        return (cut > max / 2 ? t[..cut] : t[..(max - 1)]).TrimEnd(',', ';', ':', ' ') + "…";
    }

    /// <summary>"Artist - Title.png" without characters Windows refuses in a file name.</summary>
    public static string FileName(Track track)
    {
        var name = $"{track.Artist} - {track.Title}".Trim(' ', '-');
        if (name.Length == 0) name = "Shazim";
        var bad = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToHashSet();
        var clean = new string(name.Select(c => bad.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (clean.Length > 80) clean = clean[..80].TrimEnd(' ', '.');
        return clean + ".png";
    }

    private static string Normalize(string s) =>
        new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
