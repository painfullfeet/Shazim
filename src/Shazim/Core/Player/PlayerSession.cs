using System.Text.Json;
using Shazim.Core.Models;

namespace Shazim.Core.Player;

/// <summary>
/// What was playing when Shazim closed: the song, where it was, and the songs after it, so the
/// player can pick up there next time (paused, waiting for Play). Kept in player-session.json.
/// </summary>
public sealed class PlayerSession
{
    /// <summary>Songs kept after the current one (a long queue is cut).</summary>
    public const int MaxUpcoming = 200;

    public List<Track> Tracks { get; set; } = new();
    public double PositionSeconds { get; set; }
    public DateTime SavedUtc { get; set; }

    public Track? Current => Tracks.Count > 0 ? Tracks[0] : null;

    public static string DefaultFile => Path.Combine(AppPaths.DataDirectory, "player-session.json");

    /// <summary>Session for <paramref name="current"/> and what comes next; null when there is nothing to keep.</summary>
    public static PlayerSession? From(Track? current, IEnumerable<Track> upcoming, double positionSeconds, DateTime utcNow)
    {
        if (current == null || string.IsNullOrWhiteSpace(current.Title)) return null;
        var tracks = new List<Track> { current };
        tracks.AddRange(upcoming.Take(MaxUpcoming));
        return new PlayerSession
        {
            Tracks = tracks,
            PositionSeconds = Math.Max(0, double.IsFinite(positionSeconds) ? positionSeconds : 0),
            SavedUtc = utcNow
        };
    }

    public static void Save(PlayerSession? session, string file)
    {
        try
        {
            if (session == null) { if (File.Exists(file)) File.Delete(file); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(session));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception) { /* losing the session is harmless */ }
    }

    /// <summary>The saved session, or null when none, unreadable, or older than <paramref name="maxAge"/>.</summary>
    public static PlayerSession? Load(string file, DateTime utcNow, TimeSpan maxAge)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var s = JsonSerializer.Deserialize<PlayerSession>(File.ReadAllText(file));
            if (s?.Current == null || utcNow - s.SavedUtc > maxAge) return null;
            return s;
        }
        catch (Exception) { return null; }
    }
}
