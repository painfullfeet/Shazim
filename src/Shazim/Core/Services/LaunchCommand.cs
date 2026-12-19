namespace Shazim.Core.Services;

/// <summary>
/// Commands given on the command line by the taskbar jump list ("Shazam now", "Library"…).
/// A second launch hands its command to the running Shazim through a small file, then quits.
/// </summary>
public static class LaunchCommand
{
    public const string Shazam = "shazam", Auto = "auto", PlayPause = "playpause", Next = "next", Previous = "previous";

    /// <summary>Pages a command may open (never anything else: the file is only a hint).</summary>
    public static readonly string[] Pages = { "home", "library", "search", "playlists", "radio", "stats" };

    /// <summary>The command in the arguments ("--shazam", "--page=library"…), or null.</summary>
    public static string? Parse(IEnumerable<string> args)
    {
        foreach (var raw in args)
        {
            var a = (raw ?? "").Trim().ToLowerInvariant();
            if (!a.StartsWith("--")) continue;
            a = a[2..];
            if (a is Shazam or Auto or PlayPause or Next or Previous) return a;
            if (a.StartsWith("page=") && Pages.Contains(a[5..])) return "page:" + a[5..];
        }
        return null;
    }

    /// <summary>Checks a command read back from the hand-over file.</summary>
    public static string? Validate(string? text)
    {
        var c = (text ?? "").Trim().ToLowerInvariant();
        if (c is Shazam or Auto or PlayPause or Next or Previous) return c;
        return c.StartsWith("page:") && Pages.Contains(c[5..]) ? c : null;
    }

    public static string FilePath => Path.Combine(AppPaths.DataDirectory, "launch-command.txt");

    /// <summary>Second launch: leaves the command for the running instance.</summary>
    public static void Hand(string command)
    {
        try { Directory.CreateDirectory(AppPaths.DataDirectory); File.WriteAllText(FilePath, command); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Running instance: takes the waiting command (once), or null.</summary>
    public static string? Take()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(FilePath) > TimeSpan.FromSeconds(30)) { File.Delete(FilePath); return null; }
            var text = File.ReadAllText(FilePath);
            File.Delete(FilePath);
            return Validate(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
