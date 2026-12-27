using System.Text.Json;
using Shazim.Core.Logging;
using Shazim.Core.Models;

namespace Shazim.Core.Video;

/// <summary>One song kept on disk for instant playback.</summary>
public sealed class CachedAudio
{
    public string Key { get; set; } = "";
    /// <summary>"youtube" or "soundcloud".</summary>
    public string Source { get; set; } = "youtube";
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public double Duration { get; set; }
    public long Size { get; set; }
    /// <summary>Taken since songs and clips are told apart: the best there is, whatever its length.</summary>
    public bool Checked { get; set; }
    public DateTime LastUsedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Settings read at each use: on/off, size limit, SoundCloud as a second source.</summary>
public sealed record AudioCacheOptions(bool Enabled, long MaxBytes, bool SoundCloud);

/// <summary>
/// Songs downloaded ahead of time so they start at once: the recent Shazams, and the next song of
/// the player once the current one is half played. YouTube first (the known video, else a search),
/// SoundCloud next (tracks that are not DRM-protected). The least recently played songs are removed
/// when the size limit is reached. Only artist and title, or a video id, leave the PC.
/// </summary>
public sealed class AudioCacheService
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(6);
    private readonly YtDlpService _ytdlp;
    private readonly YouTubeVideoService _videos;
    private readonly ILogger<AudioCacheService> _logger;
    private readonly Func<AudioCacheOptions> _options;
    private readonly string _dir;
    private readonly object _lock = new();
    private readonly Dictionary<string, Task<CachedAudio?>> _pending = new();
    private readonly Dictionary<string, DateTime> _failed = new();
    private Dictionary<string, CachedAudio> _byKey = new();
    private bool _loaded;

    public AudioCacheService(YtDlpService ytdlp, YouTubeVideoService videos, ILogger<AudioCacheService> logger, Func<AudioCacheOptions> options)
        : this(ytdlp, videos, logger, options, System.IO.Path.Combine(AppPaths.DataDirectory, "audio-cache")) { }

    public AudioCacheService(YtDlpService ytdlp, YouTubeVideoService videos, ILogger<AudioCacheService> logger, Func<AudioCacheOptions> options, string dir)
    {
        _ytdlp = ytdlp;
        _videos = videos;
        _logger = logger;
        _options = options;
        _dir = dir;
    }

    /// <summary>Raised (any thread) when a song was added or removed.</summary>
    public event EventHandler? Changed;

    private string IndexFile => System.IO.Path.Combine(_dir, "index.json");

    public static string KeyOf(Track t) => Local.LocalMusicLibrary.Key(t.Artist, t.Title);

    public int Count { get { EnsureLoaded(); lock (_lock) return _byKey.Count; } }
    public long TotalBytes { get { EnsureLoaded(); lock (_lock) return _byKey.Values.Sum(e => e.Size); } }
    public int Downloading { get { lock (_lock) return _pending.Count; } }

    /// <summary>The cached song for this track, or null.</summary>
    public CachedAudio? Find(Track t)
    {
        EnsureLoaded();
        lock (_lock)
        {
            if (!_byKey.TryGetValue(KeyOf(t), out var e)) return null;
            if (!File.Exists(e.Path)) { _byKey.Remove(e.Key); return null; }
            // An older copy much longer or shorter than the song: the clip. Its file goes at the next start.
            if (!e.Checked && t.DurationMs > 0 && Math.Abs(e.Duration - t.DurationMs / 1000.0) > 5) { _byKey.Remove(e.Key); return null; }
            e.LastUsedUtc = DateTime.UtcNow;
            return e;
        }
    }

    /// <summary>Downloads in the background when the cache is on (no wait, duplicates ignored).</summary>
    public void Enqueue(Track t, string? videoId = null)
    {
        if (!_options().Enabled || string.IsNullOrWhiteSpace(t.Title) || string.IsNullOrWhiteSpace(t.Artist)) return;
        _ = EnsureAsync(t, videoId);
    }

    /// <summary>The cached song, downloading it first if needed. Null when no source has it.</summary>
    public Task<CachedAudio?> EnsureAsync(Track t, string? videoId = null)
    {
        if (Find(t) is { } hit) return Task.FromResult<CachedAudio?>(hit);
        var key = KeyOf(t);
        lock (_lock)
        {
            if (_failed.TryGetValue(key, out var when) && DateTime.UtcNow - when < RetryAfter) return Task.FromResult<CachedAudio?>(null);
            if (_pending.TryGetValue(key, out var running)) return running;
            var task = DownloadAsync(t, key, videoId);
            if (!task.IsCompleted) _pending[key] = task;
            return task;
        }
    }

    /// <summary>Keeps a YouTube song (AAC) that was just streamed in full, when the cache is on.</summary>
    public void Add(Track t, string videoId, byte[] audio, double duration)
    {
        if (!_options().Enabled || !YouTubeVideoService.IsVideoId(videoId) || Find(t) != null) return;
        var key = KeyOf(t);
        lock (_lock) if (_pending.ContainsKey(key)) return; // being downloaded: same file
        try
        {
            Directory.CreateDirectory(_dir);
            var path = System.IO.Path.Combine(_dir, "yt-" + videoId + ".m4a");
            File.WriteAllBytes(path, audio);
            lock (_lock) _byKey[key] = new CachedAudio { Key = key, Id = videoId, Path = path, Duration = duration, Size = audio.Length, Checked = true };
            Evict(keep: key);
            Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning("Audio cache: {Message}", ex.Message); }
    }

    private async Task<CachedAudio?> DownloadAsync(Track t, string key, string? videoId)
    {
        try
        {
            await Task.Yield();
            if (videoId == null)
            {
                try { videoId = (await _videos.FindAsync(t).ConfigureAwait(false)).PlayOrder.FirstOrDefault()?.Id; }
                catch (Exception ex) when (ex is YouTubeLookupException or HttpRequestException or TaskCanceledException) { }
            }
            var query = YtDlpService.SearchQuery(t.Artist, t.Title);
            var target = videoId != null && YouTubeVideoService.IsVideoId(videoId) ? "https://www.youtube.com/watch?v=" + videoId : "ytsearch1:" + query;
            var d = await _ytdlp.DownloadAsync(target, _dir, soundCloud: false).ConfigureAwait(false);
            string source = "youtube";
            if (d == null && _options().SoundCloud)
            {
                d = await _ytdlp.DownloadAsync("scsearch8:" + query, _dir, soundCloud: true).ConfigureAwait(false);
                source = "soundcloud";
            }
            if (d == null)
            {
                lock (_lock) _failed[key] = DateTime.UtcNow;
                return null;
            }
            var entry = new CachedAudio
            {
                Key = key, Source = source, Id = d.Id, Path = d.Path, Duration = d.Duration,
                Size = new FileInfo(d.Path).Length, LastUsedUtc = DateTime.UtcNow, Checked = true,
            };
            lock (_lock) _byKey[key] = entry;
            Evict(keep: key);
            Save();
            _logger.LogInformation("Cached {Source} {Id} ({Size} KB)", source, d.Id, entry.Size / 1024);
            Changed?.Invoke(this, EventArgs.Empty);
            return entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Audio cache: {Message}", ex.Message);
            return null;
        }
        finally
        {
            lock (_lock) _pending.Remove(key);
        }
    }

    /// <summary>Removes the least recently played songs until the cache fits its limit.</summary>
    private void Evict(string? keep)
    {
        long max = Math.Max(50L * 1024 * 1024, _options().MaxBytes);
        List<CachedAudio> gone = new();
        lock (_lock)
        {
            long total = _byKey.Values.Sum(e => e.Size);
            foreach (var e in _byKey.Values.Where(e => e.Key != keep).OrderBy(e => e.LastUsedUtc).ToList())
            {
                if (total <= max) break;
                _byKey.Remove(e.Key);
                total -= e.Size;
                gone.Add(e);
            }
        }
        foreach (var e in gone) TryDelete(e.Path);
    }

    /// <summary>Applies a new size limit now.</summary>
    public void Trim()
    {
        EnsureLoaded();
        Evict(keep: null);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes every cached song (files being played are skipped and removed next time).</summary>
    public void Clear()
    {
        EnsureLoaded();
        List<CachedAudio> all;
        lock (_lock) { all = _byKey.Values.ToList(); _byKey.Clear(); _failed.Clear(); }
        foreach (var e in all) TryDelete(e.Path);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void EnsureLoaded()
    {
        lock (_lock)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(IndexFile) && JsonSerializer.Deserialize<List<CachedAudio>>(File.ReadAllText(IndexFile)) is { } list)
                    _byKey = list.Where(e => File.Exists(e.Path)).GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First());
                // Files left by an interrupted download or an older index.
                if (Directory.Exists(_dir))
                {
                    var known = new HashSet<string>(_byKey.Values.Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
                    foreach (var f in Directory.EnumerateFiles(_dir).Where(f => !f.EndsWith("index.json", StringComparison.OrdinalIgnoreCase) && !known.Contains(f)))
                        TryDelete(f);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
    }

    private void Save()
    {
        try
        {
            List<CachedAudio> list;
            lock (_lock) list = _byKey.Values.ToList();
            Directory.CreateDirectory(_dir);
            var tmp = IndexFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list));
            File.Move(tmp, IndexFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
