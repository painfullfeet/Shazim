using System.Text.Json;
using Shazim.Core.Models;
using Shazim.Core.Services;

namespace Shazim.Core.Lyrics;

/// <summary>
/// How much earlier or later the lyrics of a song should run, chosen with the "±" buttons and
/// remembered per song (same artist and title, whatever the source), in lyrics-offsets.json.
/// The value is added to the song's position: positive makes the lyrics come sooner. Thread-safe.
/// </summary>
public sealed class LyricsOffsets
{
    public const double Step = 0.5;
    public const double Max = 30;
    /// <summary>A clip may start minutes before its song.</summary>
    public const double MaxClip = 1800;

    private readonly string _file;
    private readonly object _lock = new();
    private Dictionary<string, double>? _offsets;

    public LyricsOffsets() : this(Path.Combine(AppPaths.DataDirectory, "lyrics-offsets.json")) { }

    public LyricsOffsets(string file) => _file = file;

    /// <summary>Raised after an offset changed (any thread).</summary>
    public event EventHandler? Changed;

    /// <summary>The key of a song: main artist and title without "(Remastered)" and the like.</summary>
    public static string Key(Track track) =>
        (TrackExtrasService.MainArtist(track.Artist) + "\u0001" + TrackExtrasService.CleanTitle(track.Title)).ToLowerInvariant();

    /// <summary>The clip of a song has its own timing.</summary>
    private static string Key(Track track, bool clip) => clip ? Key(track) + "\u0001clip" : Key(track);

    /// <summary>Offset of this song in seconds (0 when never set).</summary>
    public double Get(Track? track, bool clip = false)
    {
        if (track == null) return 0;
        lock (_lock) return Load().TryGetValue(Key(track, clip), out var v) ? v : 0;
    }

    /// <summary>Moves the lyrics of this song by <paramref name="delta"/> seconds; returns the new offset.</summary>
    public double Add(Track track, double delta, bool clip = false)
    {
        double value;
        lock (_lock)
        {
            var map = Load();
            var key = Key(track, clip);
            map.TryGetValue(key, out var old);
            value = Math.Round(Math.Clamp(old + delta, clip ? -MaxClip : -Max, clip ? MaxClip : Max), 1);
            if (Math.Abs(value) < 0.05) { value = 0; map.Remove(key); }
            else map[key] = value;
            Save(map);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return value;
    }

    /// <summary>Back to the timing of the lyrics source.</summary>
    public void Reset(Track track, bool clip = false)
    {
        lock (_lock)
        {
            var map = Load();
            if (!map.Remove(Key(track, clip))) return;
            Save(map);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private Dictionary<string, double> Load()
    {
        if (_offsets != null) return _offsets;
        try
        {
            if (File.Exists(_file))
                _offsets = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(_file));
        }
        catch (Exception) { /* unreadable file: start again */ }
        return _offsets ??= new Dictionary<string, double>();
    }

    private void Save(Dictionary<string, double> map)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(map));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception) { /* not worth bothering the user: the offset still works this session */ }
    }
}
