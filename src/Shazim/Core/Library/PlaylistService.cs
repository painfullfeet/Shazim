using System.Text.Json;
using Shazim.Core.Models;

namespace Shazim.Core.Library;

/// <summary>A playlist made by the user.</summary>
public sealed class Playlist
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Shown at the top of the list, whatever its last change.</summary>
    public bool Pinned { get; set; }
    /// <summary>Full copies of the tracks, so search results and Shazams alike can be added.</summary>
    public List<Track> Tracks { get; set; } = new();

    public double TotalSeconds => Tracks.Sum(t => t.DurationMs) / 1000.0;
}

/// <summary>The user's playlists, saved in the data folder (playlists.json). Thread-safe.</summary>
public sealed class PlaylistService
{
    public const int MaxNameLength = 60;
    private readonly string _file;
    private readonly object _lock = new();
    private List<Playlist>? _all;

    public PlaylistService() : this(Path.Combine(AppPaths.DataDirectory, "playlists.json")) { }
    public PlaylistService(string file) => _file = file;

    /// <summary>Raised (any thread) after every change.</summary>
    public event EventHandler? Changed;

    public static string KeyOf(Track t) =>
        (Services.TrackExtrasService.MainArtist(t.Artist) + "\u0001" + Services.TrackExtrasService.CleanTitle(t.Title)).ToLowerInvariant();

    /// <summary>All playlists: pinned ones first, then most recently changed first (copies: safe to read anywhere).</summary>
    public IReadOnlyList<Playlist> All()
    {
        lock (_lock)
        {
            Load();
            return _all!.OrderByDescending(p => p.Pinned).ThenByDescending(p => p.UpdatedUtc).Select(Copy).ToList();
        }
    }

    public Playlist? Get(string id) { lock (_lock) { Load(); return _all!.FirstOrDefault(p => p.Id == id) is { } p ? Copy(p) : null; } }

    public Playlist Create(string name, IEnumerable<Track>? tracks = null)
    {
        var p = new Playlist { Name = CleanName(name) };
        if (tracks != null) foreach (var t in tracks) if (!p.Tracks.Any(x => KeyOf(x) == KeyOf(t))) p.Tracks.Add(t);
        Mutate(all => all.Add(p));
        return Copy(p);
    }

    public void Rename(string id, string name) => Mutate(all => { if (Find(all, id) is { } p) { p.Name = CleanName(name); p.UpdatedUtc = DateTime.UtcNow; } });
    /// <summary>Pins or unpins a playlist (does not count as a change of its content).</summary>
    public void SetPinned(string id, bool pinned) => Mutate(all => { if (Find(all, id) is { } p) p.Pinned = pinned; });
    public void Delete(string id) => Mutate(all => all.RemoveAll(p => p.Id == id));

    /// <summary>Adds a track at the end; false when it is already in the playlist.</summary>
    public bool Add(string id, Track track)
    {
        bool added = false;
        Mutate(all =>
        {
            if (Find(all, id) is not { } p || p.Tracks.Any(t => KeyOf(t) == KeyOf(track))) return;
            p.Tracks.Add(track);
            p.UpdatedUtc = DateTime.UtcNow;
            added = true;
        });
        return added;
    }

    public void RemoveAt(string id, int index) => Mutate(all =>
    {
        if (Find(all, id) is { } p && index >= 0 && index < p.Tracks.Count) { p.Tracks.RemoveAt(index); p.UpdatedUtc = DateTime.UtcNow; }
    });

    /// <summary>Moves a track up or down by one.</summary>
    public void Move(string id, int index, int delta) => Mutate(all =>
    {
        if (Find(all, id) is not { } p) return;
        int to = index + delta;
        if (index < 0 || index >= p.Tracks.Count || to < 0 || to >= p.Tracks.Count) return;
        (p.Tracks[index], p.Tracks[to]) = (p.Tracks[to], p.Tracks[index]);
        p.UpdatedUtc = DateTime.UtcNow;
    });

    /// <summary>Replaces the order of the tracks (same songs only: anything else is ignored).</summary>
    public void SetOrder(string id, IReadOnlyList<Track> order) => Mutate(all =>
    {
        if (Find(all, id) is not { } p || order.Count != p.Tracks.Count) return;
        var keys = p.Tracks.Select(KeyOf).OrderBy(k => k, StringComparer.Ordinal);
        if (!keys.SequenceEqual(order.Select(KeyOf).OrderBy(k => k, StringComparer.Ordinal))) return;
        p.Tracks = order.ToList();
        p.UpdatedUtc = DateTime.UtcNow;
    });

    public bool Contains(string id, Track track) { lock (_lock) { Load(); return Find(_all!, id)?.Tracks.Any(t => KeyOf(t) == KeyOf(track)) == true; } }

    public static string CleanName(string name)
    {
        var n = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (n.Length > MaxNameLength) n = n[..MaxNameLength].TrimEnd();
        return n.Length == 0 ? "Playlist" : n;
    }

    private static Playlist? Find(List<Playlist> all, string id) => all.FirstOrDefault(p => p.Id == id);

    private static Playlist Copy(Playlist p) => new()
    {
        Id = p.Id, Name = p.Name, CreatedUtc = p.CreatedUtc, UpdatedUtc = p.UpdatedUtc, Pinned = p.Pinned, Tracks = p.Tracks.ToList(),
    };

    private void Mutate(Action<List<Playlist>> change)
    {
        lock (_lock)
        {
            Load();
            change(_all!);
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Load()
    {
        if (_all != null) return;
        try
        {
            _all = File.Exists(_file) ? JsonSerializer.Deserialize<List<Playlist>>(File.ReadAllText(_file)) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _all = new();
            try { if (File.Exists(_file)) File.Copy(_file, _file + ".broken", overwrite: true); } catch (IOException) { }
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_all));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
