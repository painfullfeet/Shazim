using System.Globalization;
using System.Text;
using System.Text.Json;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Local;

/// <summary>One audio file on the user's PC.</summary>
public sealed class LocalFile
{
    public string Path { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Title { get; set; } = "";
    public string Album { get; set; } = "";
    public long DurationMs { get; set; }
    /// <summary>Loudness correction in dB (ReplayGain tag, or measured by Shazim), null until known.</summary>
    public double? GainDb { get; set; }
    public long Size { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public string Format => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
}

/// <summary>
/// The user's own music files (MP3, FLAC, M4A, WAV, WMA): indexed once (tags read with TagLib#),
/// then a track found by Shazim plays from the file when the user has it — best quality, every audio option.
/// The index lives in the data folder; files are never modified.
/// </summary>
public sealed class LocalMusicLibrary
{
    public static readonly string[] Extensions = { ".mp3", ".flac", ".m4a", ".aac", ".wav", ".wma" };
    private readonly ILogger<LocalMusicLibrary> _logger;
    private readonly string _indexFile;
    private readonly object _lock = new();
    private Dictionary<string, LocalFile> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, LocalFile> _byKey = new();
    private bool _loaded;

    public LocalMusicLibrary(ILogger<LocalMusicLibrary> logger) : this(logger, System.IO.Path.Combine(AppPaths.DataDirectory, "localmusic.json")) { }

    public LocalMusicLibrary(ILogger<LocalMusicLibrary> logger, string indexFile)
    {
        _logger = logger;
        _indexFile = indexFile;
    }

    public event EventHandler? Changed;
    public bool IsScanning { get; private set; }

    public int Count { get { EnsureLoaded(); lock (_lock) return _byPath.Count; } }

    /// <summary>The file for this track, or null.</summary>
    public LocalFile? Find(Track track)
    {
        EnsureLoaded();
        lock (_lock) return _byKey.TryGetValue(Key(track.Artist, track.Title), out var f) && File.Exists(f.Path) ? f : null;
    }

    /// <summary>Same artist (main one) and title, ignoring case, accents, "(feat. …)", "- Remastered"…</summary>
    public static string Key(string artist, string title) =>
        Fold(Services.TrackExtrasService.MainArtist(artist)) + "\u0001" + Fold(Services.TrackExtrasService.CleanTitle(title));

    private static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder();
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>"Artist - Title.mp3" (or "01 - Artist - Title") when a file has no tags.</summary>
    public static (string Artist, string Title) FromFileName(string path)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path).Replace('_', ' ').Trim();
        var parts = name.Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count >= 2 && parts[0].All(char.IsDigit)) parts.RemoveAt(0);
        return parts.Count >= 2 ? (parts[0], string.Join(" - ", parts.Skip(1))) : ("", name);
    }

    /// <summary>Indexes the folders (only new or changed files are read). Runs on a worker thread.</summary>
    public Task ScanAsync(IEnumerable<string> folders, CancellationToken ct = default) => Task.Run(() =>
    {
        EnsureLoaded();
        IsScanning = true;
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, LocalFile> old;
            lock (_lock) old = new(_byPath, StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, LocalFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in folders.Where(Directory.Exists))
            {
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(folder, "*.*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var path in files)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Array.IndexOf(Extensions, System.IO.Path.GetExtension(path).ToLowerInvariant()) < 0 || !seen.Add(path)) continue;
                    try
                    {
                        var info = new FileInfo(path);
                        if (old.TryGetValue(path, out var known) && known.Size == info.Length && known.ModifiedUtc == info.LastWriteTimeUtc)
                        {
                            result[path] = known;
                            continue;
                        }
                        result[path] = Read(path, info);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            lock (_lock) Rebuild(result.Values);
            Save();
            _logger.LogInformation("Local music indexed: {Count} files", result.Count);
        }
        finally
        {
            IsScanning = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }, ct);

    private LocalFile Read(string path, FileInfo info)
    {
        var f = new LocalFile { Path = path, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc };
        try
        {
            using var tag = TagLib.File.Create(path);
            f.Artist = (tag.Tag.FirstPerformer ?? tag.Tag.FirstAlbumArtist ?? "").Trim();
            f.Title = (tag.Tag.Title ?? "").Trim();
            f.Album = (tag.Tag.Album ?? "").Trim();
            f.DurationMs = (long)tag.Properties.Duration.TotalMilliseconds;
            if (!double.IsNaN(tag.Tag.ReplayGainTrackGain) && tag.Tag.ReplayGainTrackGain is > -30 and < 30) f.GainDb = tag.Tag.ReplayGainTrackGain;
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or TagLib.UnsupportedFormatException or IOException or UnauthorizedAccessException or NotImplementedException) { }
        if (f.Artist.Length == 0 || f.Title.Length == 0)
        {
            var (a, t) = FromFileName(path);
            if (f.Artist.Length == 0) f.Artist = a;
            if (f.Title.Length == 0) f.Title = t;
        }
        return f;
    }

    /// <summary>Remembers a measured loudness correction (saved with the index).</summary>
    public void SetGain(LocalFile file, double gainDb)
    {
        lock (_lock) file.GainDb = Math.Round(gainDb, 2);
        Save();
    }

    private void Rebuild(IEnumerable<LocalFile> files)
    {
        _byPath = files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        _byKey = new();
        foreach (var f in _byPath.Values.OrderBy(f => f.Format == "FLAC" || f.Format == "WAV" ? 0 : 1)) // lossless wins
            if (f.Artist.Length > 0 && f.Title.Length > 0) _byKey.TryAdd(Key(f.Artist, f.Title), f);
    }

    private void EnsureLoaded()
    {
        lock (_lock)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(_indexFile) && JsonSerializer.Deserialize<List<LocalFile>>(File.ReadAllText(_indexFile)) is { } list) Rebuild(list);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
    }

    private void Save()
    {
        try
        {
            List<LocalFile> list;
            lock (_lock) list = _byPath.Values.ToList();
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_indexFile)!);
            var tmp = _indexFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list));
            File.Move(tmp, _indexFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
