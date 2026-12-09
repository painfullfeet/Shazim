namespace Shazim.Core.Security;

/// <summary>
/// Turns a platform's web link into the link of its desktop app, when that app is installed:
/// Spotify (spotify:), Deezer (deezer://), Apple Music links (music://) which open in the Apple
/// Music app or in Cider. Only links of those three sites are converted.
/// </summary>
public static class AppLinks
{
    /// <summary>The app link for <paramref name="webUrl"/>, or null when there is none. <paramref name="hasHandler"/> tells whether a scheme is registered.</summary>
    public static string? ToApp(string? webUrl, Func<string, bool> hasHandler)
    {
        if (!Uri.TryCreate(webUrl, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        var host = u.Host.ToLowerInvariant();
        var path = u.AbsolutePath.Trim('/');
        if (host == "open.spotify.com" && hasHandler("spotify"))
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0] is "track" or "album" or "artist" or "playlist" && IsToken(parts[1])) return $"spotify:{parts[0]}:{parts[1]}";
            if (parts.Length >= 2 && parts[0] == "search") return "spotify:search:" + Uri.EscapeDataString(Uri.UnescapeDataString(string.Join("/", parts.Skip(1))));
            return null;
        }
        if ((host == "www.deezer.com" || host == "deezer.com") && hasHandler("deezer"))
            return "deezer://www.deezer.com/" + path + u.Query;
        if (host == "music.apple.com" && hasHandler("music"))
            return "music://music.apple.com/" + path + u.Query;
        return null;
    }

    private static bool IsToken(string s) => s.Length is > 5 and < 64 && s.All(char.IsLetterOrDigit);

    /// <summary>True when an app link produced here is safe to open (scheme and host it was built from).</summary>
    public static bool IsAppLink(string link) =>
        (link.StartsWith("spotify:", StringComparison.Ordinal) && !link.Contains("//") && link.Length < 300) ||
        link.StartsWith("deezer://www.deezer.com/", StringComparison.Ordinal) ||
        link.StartsWith("music://music.apple.com/", StringComparison.Ordinal);
}
