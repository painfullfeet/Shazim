using System.Text.Json;

namespace Shazim.Core.Library;

/// <summary>
/// Tracks pinned at the top of the library (pins.json in the data folder), newest pin first.
/// Playlists carry their own <see cref="Playlist.Pinned"/> flag. Thread-safe.
/// </summary>
public sealed class PinService
{
    /// <summary>Above this, the oldest pin is dropped: a pin is for a handful of songs.</summary>
    public const int MaxPins = 30;

    private readonly string _file;
    private readonly object _lock = new();
    private List<string>? _ids;

    public PinService() : this(Path.Combine(AppPaths.DataDirectory, "pins.json")) { }
    public PinService(string file) => _file = file;

    /// <summary>Raised (any thread) after a pin is added or removed.</summary>
    public event EventHandler? Changed;

    /// <summary>Pinned track ids, newest pin first.</summary>
    public IReadOnlyList<string> Pinned() { lock (_lock) { Load(); return _ids!.ToList(); } }

    public bool IsPinned(string trackId) { lock (_lock) { Load(); return _ids!.Contains(trackId); } }

    /// <summary>Pins or unpins a track; returns true when it is now pinned.</summary>
    public bool Toggle(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;
        bool pinned;
        lock (_lock)
        {
            Load();
            pinned = !_ids!.Remove(trackId);
            if (pinned)
            {
                _ids.Insert(0, trackId);
                if (_ids.Count > MaxPins) _ids.RemoveRange(MaxPins, _ids.Count - MaxPins);
            }
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return pinned;
    }

    /// <summary>
    /// The same items with the pinned ones first (in pin order: newest pin on top), the rest in their own order.
    /// </summary>
    public static List<T> PinnedFirst<T>(IEnumerable<T> items, Func<T, string> idOf, IReadOnlyList<string> pinned)
    {
        var list = items.ToList();
        if (pinned.Count == 0) return list;
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < pinned.Count; i++) rank.TryAdd(pinned[i], i);
        var top = list.Where(x => rank.ContainsKey(idOf(x))).OrderBy(x => rank[idOf(x)]);
        return top.Concat(list.Where(x => !rank.ContainsKey(idOf(x)))).ToList();
    }

    private void Load()
    {
        if (_ids != null) return;
        try
        {
            _ids = File.Exists(_file) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_file)) ?? new() : new();
            _ids = _ids.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Take(MaxPins).ToList();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _ids = new();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_ids));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
