using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;

namespace Shazim.Core.Video;

/// <summary>
/// yt-dlp (github.com/yt-dlp/yt-dlp, public domain) turns a YouTube video id into a direct audio
/// stream address, so the song plays in Shazim's own audio engine (EQ, output device, crossfade).
///
/// Light on disk and fast:
/// - downloaded once on first use (the "win" folder build: no unpacking to %TEMP% at each start),
///   checked against the official SHA2-256SUMS, then updated at most once a week;
/// - nothing is downloaded per song: only the stream address is asked (-g), the audio is streamed,
///   and yt-dlp's own cache is off (--no-cache-dir, --no-config);
/// - addresses are kept in memory until YouTube makes them expire, and the next song's is asked ahead.
/// </summary>
public sealed class YtDlpService
{
    private const string Releases = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";
    private const string Asset = "yt-dlp_win.zip";
    private static readonly TimeSpan UpdateEvery = TimeSpan.FromDays(7);

    private readonly IAppHttpClientFactory _http;
    private readonly ILogger<YtDlpService> _logger;
    private readonly string _root;
    private readonly SemaphoreSlim _installGate = new(1, 1);
    private readonly SemaphoreSlim _runGate = new(2, 2);
    /// <summary>Downloads run one at a time, apart from stream lookups (which must stay fast).</summary>
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private readonly Dictionary<string, AudioStream> _streams = new();
    private readonly Dictionary<string, Task<AudioStream?>> _pending = new();

    public YtDlpService(IAppHttpClientFactory http, ILogger<YtDlpService> logger)
        : this(http, logger, Path.Combine(AppPaths.DataDirectory, "yt-dlp")) { }

    public YtDlpService(IAppHttpClientFactory http, ILogger<YtDlpService> logger, string root)
    {
        _http = http;
        _logger = logger;
        _root = root;
    }

    private string AppDir => Path.Combine(_root, "app");
    private string Exe => Path.Combine(AppDir, "yt-dlp.exe");
    private string Stamp => Path.Combine(_root, "installed.txt");

    public bool IsInstalled => File.Exists(Exe);

    /// <summary>Size on disk (bytes), for the settings.</summary>
    public long DiskBytes
    {
        get
        {
            try { return Directory.Exists(_root) ? new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
            catch (IOException) { return 0; }
        }
    }

    /// <summary>Installs yt-dlp when missing, or refreshes it once a week (YouTube changes often).</summary>
    public async Task<bool> EnsureAsync(CancellationToken ct = default)
    {
        if (IsInstalled && !UpdateDue()) return true;
        await _installGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsInstalled && !UpdateDue()) return true;
            try
            {
                await InstallAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException)
            {
                _logger.LogWarning("yt-dlp not installed/updated: {Message}", ex.Message);
                if (IsInstalled) TouchStamp(); // keep the old one, try again next week
            }
            return IsInstalled;
        }
        finally { _installGate.Release(); }
    }

    private bool UpdateDue()
    {
        try { return !File.Exists(Stamp) || DateTime.UtcNow - File.GetLastWriteTimeUtc(Stamp) > UpdateEvery; }
        catch (IOException) { return true; }
    }

    private void TouchStamp()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Stamp, DateTime.UtcNow.ToString("O"));
    }

    private async Task InstallAsync(CancellationToken ct)
    {
        var client = _http.CreateClient();
        var sums = await client.GetStringAsync(Releases + "SHA2-256SUMS", ct).ConfigureAwait(false);
        var expected = ExpectedHash(sums, Asset) ?? throw new InvalidDataException("yt-dlp checksum not found");

        // Already the latest? (the stamp keeps the hash of the installed build)
        var installedHash = Path.Combine(_root, "hash.txt");
        if (IsInstalled && File.Exists(installedHash) && File.ReadAllText(installedHash).Trim() == expected) { TouchStamp(); return; }

        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "download.zip");
        try
        {
            using (var response = await client.GetAsync(Releases + Asset, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(zip);
                await response.Content.CopyToAsync(file, ct).ConfigureAwait(false);
            }
            string actual;
            await using (var f = File.OpenRead(zip)) actual = Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (actual != expected) throw new InvalidDataException("yt-dlp download corrupted (checksum mismatch)");

            var fresh = Path.Combine(_root, "app.new");
            if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            ZipFile.ExtractToDirectory(zip, fresh);
            if (!File.Exists(Path.Combine(fresh, "yt-dlp.exe"))) throw new InvalidDataException("yt-dlp.exe missing from the archive");

            DropStandby(); // it runs from the folder about to move
            var old = Path.Combine(_root, "app.old");
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(AppDir)) Directory.Move(AppDir, old);
            Directory.Move(fresh, AppDir);
            try { Directory.Delete(old, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            File.WriteAllText(installedHash, expected);
            TouchStamp();
            _logger.LogInformation("yt-dlp installed ({Hash})", expected[..12]);
        }
        finally
        {
            try { File.Delete(zip); } catch (IOException) { }
        }
    }

    /// <summary>The hash for <paramref name="asset"/> in a SHA2-256SUMS file. Public for tests.</summary>
    public static string? ExpectedHash(string sums, string asset)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].Trim().TrimStart('*') == asset && parts[0].Length == 64) return parts[0].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>
    /// Audio stream of a video (AAC/M4A, readable by Windows), or null. Two requests for the same
    /// video share one yt-dlp run; known streams are answered at once.
    /// </summary>
    public Task<AudioStream?> GetAudioAsync(string videoId, CancellationToken ct = default) =>
        YouTubeVideoService.IsVideoId(videoId) ? Get(videoId, "https://www.youtube.com/watch?v=" + videoId, ct) : Task.FromResult<AudioStream?>(null);

    /// <summary>
    /// When no video is known for a track: lets yt-dlp search YouTube for "artist - title" (first result
    /// under 15 minutes). Only the artist and title are sent.
    /// </summary>
    public Task<AudioStream?> SearchAudioAsync(string artist, string title, CancellationToken ct = default)
    {
        var q = SearchQuery(artist, title);
        return q.Length < 3 ? Task.FromResult<AudioStream?>(null) : Get("q:" + q.ToLowerInvariant(), "ytsearch1:" + q, ct);
    }

    /// <summary>"Main artist - clean title", the query used to search YouTube. Public for tests.</summary>
    public static string SearchQuery(string artist, string title) =>
        $"{Services.TrackExtrasService.MainArtist(artist)} - {Services.TrackExtrasService.CleanTitle(title)}".Trim(' ', '-');

    /// <summary>A stream already known and still valid (no wait).</summary>
    public bool TryGetCached(string videoId, out AudioStream stream) => TryGet(videoId, out stream);

    public bool TryGetCachedSearch(string artist, string title, out AudioStream stream) =>
        TryGet("q:" + SearchQuery(artist, title).ToLowerInvariant(), out stream);

    /// <summary>Asks the next song's stream ahead of time (no wait).</summary>
    public void Prefetch(string videoId) => _ = GetAudioAsync(videoId);
    public void PrefetchSearch(string artist, string title) => _ = SearchAudioAsync(artist, title);

    private bool TryGet(string key, out AudioStream stream)
    {
        lock (_streams)
        {
            if (_streams.TryGetValue(key, out var k) && k.Expires > DateTime.UtcNow) { stream = k; return true; }
        }
        stream = null!;
        return false;
    }

    private Task<AudioStream?> Get(string key, string target, CancellationToken ct)
    {
        lock (_streams)
        {
            if (_streams.TryGetValue(key, out var known) && known.Expires > DateTime.UtcNow) return Task.FromResult<AudioStream?>(known);
            if (!_pending.TryGetValue(key, out var task))
            {
                // Shared by every caller, so one caller giving up does not cancel the others.
                task = ResolveAsync(key, target);
                if (!task.IsCompleted) _pending[key] = task;
            }
            return ct.CanBeCanceled ? task.WaitAsync(ct).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : null, TaskScheduler.Default) : task;
        }
    }

    private async Task<AudioStream?> ResolveAsync(string key, string target)
    {
        try
        {
            if (!await EnsureAsync().ConfigureAwait(false)) return null;
            await _runGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var s = await RunAsync(target).ConfigureAwait(false);
                if (s != null)
                    lock (_streams)
                    {
                        _streams[key] = s;
                        _streams[s.VideoId] = s; // a search also answers its video
                    }
                return s;
            }
            finally { _runGate.Release(); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogInformation("yt-dlp: no stream for {Target} ({Message})", target, ex.Message);
            return null;
        }
        finally
        {
            lock (_streams) _pending.Remove(key);
        }
    }

    private async Task<AudioStream?> RunAsync(string target)
    {
        // yt-dlp's own start takes half of the wait: a copy already started only has to be told the address.
        // ponytail: plain ASCII only (a pipe's encoding is Windows' code page); searches with accents start cold.
        var watch = Stopwatch.StartNew();
        var ready = target.All(c => c is >= ' ' and <= '~') ? TakeStandby() : null;
        var (stdout, stderr) = ready != null
            ? await FinishAsync(ready, target, TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false)
            : await RunRawAsync(Args(target), TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false);
        StandBy();
        var s = Parse(stdout);
        _logger.LogDebug("yt-dlp answered in {Ms} ms ({Start})", watch.ElapsedMilliseconds, ready != null ? "started ahead" : "cold");
        if (s == null) _logger.LogInformation("yt-dlp {Target}: {Error}", target, Trim(stderr));
        return s;
    }

    // ===== A copy of yt-dlp started ahead =====

    private static readonly TimeSpan StandbyLife = TimeSpan.FromMinutes(10);
    private readonly object _standbyLock = new();
    private Process? _standby;
    private Timer? _standbyTimer;

    /// <summary>Starts yt-dlp ahead of the next song; it waits for an address, and leaves after ten idle minutes (or with Shazim).</summary>
    public void StandBy()
    {
        lock (_standbyLock)
        {
            _standbyTimer ??= new Timer(_ => DropStandby());
            _standbyTimer.Change(StandbyLife, Timeout.InfiniteTimeSpan);
            if (_standby is { HasExited: false } || !IsInstalled) return;
            try { _standby = Start(Args("-").SkipLast(2).Concat(new[] { "-a", "-" }), lowPriority: false, input: true); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { _standby = null; }
        }
    }

    private Process? TakeStandby()
    {
        lock (_standbyLock)
        {
            var p = _standby;
            _standby = null;
            if (p is not { HasExited: true }) return p;
            p.Dispose();
            return null;
        }
    }

    private void DropStandby()
    {
        if (TakeStandby() is not { } p) return;
        try { p.Kill(entireProcessTree: true); p.WaitForExit(2000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        p.Dispose();
    }

    private Process Start(IEnumerable<string> args, bool lowPriority, bool input)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input,
            WorkingDirectory = AppDir,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi) ?? throw new InvalidOperationException("yt-dlp did not start");
        if (lowPriority) try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        return p;
    }

    /// <summary>Runs yt-dlp to its end. Downloads are done at low priority; an address someone waits for is not.</summary>
    private Task<(string Out, string Err)> RunRawAsync(IEnumerable<string> args, TimeSpan limit, CancellationToken ct, bool lowPriority = false) =>
        FinishAsync(Start(args, lowPriority, input: false), null, limit, ct);

    private static async Task<(string Out, string Err)> FinishAsync(Process p, string? target, TimeSpan limit, CancellationToken ct)
    {
        using var _ = p;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            if (target != null)
            {
                await p.StandardInput.WriteLineAsync(target).ConfigureAwait(false);
                p.StandardInput.Close();
            }
            var stdout = p.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return (await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
    }

    // ===== Download (for the audio cache) =====

    /// <summary>
    /// Downloads one song's audio into <paramref name="folder"/>: a YouTube video address or a
    /// "ytsearch1:" query (AAC), or a SoundCloud search (the first track that is not DRM-protected,
    /// not a 30-second preview). Nothing else is written: no cache, no thumbnails, no .part files.
    /// </summary>
    public async Task<DownloadedAudio?> DownloadAsync(string target, string folder, bool soundCloud, CancellationToken ct = default)
    {
        if (!await EnsureAsync(ct).ConfigureAwait(false)) return null;
        Directory.CreateDirectory(folder);
        await _downloadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (stdout, stderr) = await RunRawAsync(DownloadArgs(target, folder, soundCloud), TimeSpan.FromMinutes(3), ct, lowPriority: true).ConfigureAwait(false);
            var d = ParseDownload(stdout);
            if (d == null) _logger.LogInformation("yt-dlp download {Target}: {Error}", target, Trim(stderr));
            return d;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.LogInformation("yt-dlp download stopped for {Target} ({Message})", target, ex.Message);
            return null;
        }
        finally { _downloadGate.Release(); }
    }

    /// <summary>Command line for a download. Public for tests.</summary>
    public static IReadOnlyList<string> DownloadArgs(string target, string folder, bool soundCloud) => new[]
    {
        "-f", soundCloud
            ? "hls_aac_160k/hls_aac_96k/http_mp3_1_0/http_mp3/bestaudio[acodec^=mp4a]/bestaudio[acodec=mp3]"
            : "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/140/18",
        "--no-simulate", "--print", "id", "--print", "duration", "--print", "after_move:filepath",
        "-o", Path.Combine(folder, (soundCloud ? "sc-" : "yt-") + "%(id)s.%(ext)s"),
        "-i", "--max-downloads", "1",
        "--no-playlist", "--no-cache-dir", "--no-config", "--no-warnings", "--no-progress", "--no-mtime", "--no-part",
        "--concurrent-fragments", "4", "--socket-timeout", "15",
        "--match-filter", "duration>45 & duration<900", "--",
        target,
    };

    /// <summary>Reads a download's answer: id, duration, then the file written. Public for tests.</summary>
    public static DownloadedAudio? ParseDownload(string output)
    {
        var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var path = lines.LastOrDefault(l => Path.IsPathFullyQualified(l) && File.Exists(l));
        if (path == null || lines.Count < 2) return null;
        double duration = double.TryParse(lines[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
        return new DownloadedAudio(lines[0], duration, path);
    }

    /// <summary>
    /// Command line: AAC audio (Windows plays it natively); prints only the video id, its length and
    /// the stream address (nothing is downloaded); no cache, no config files.
    /// </summary>
    public static IReadOnlyList<string> Args(string target) => new[]
    {
        "-f", "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/140/18",
        "--print", "id", "--print", "duration", "--print", "urls",
        "--no-playlist", "--no-cache-dir", "--no-config", "--no-warnings", "--no-progress",
        "--socket-timeout", "10", "--match-filter", "duration<900", "--",
        target,
    };

    /// <summary>Reads yt-dlp's answer: id, duration (seconds), address. Public for tests.</summary>
    public static AudioStream? Parse(string output)
    {
        var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var id = lines.FirstOrDefault(YouTubeVideoService.IsVideoId);
        var url = ParseUrl(output);
        if (id == null || url == null) return null;
        double duration = lines.Select(l => double.TryParse(l, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0)
                               .FirstOrDefault(d => d > 0);
        return new AudioStream(id, url, duration, ExpiresAt(url));
    }

    /// <summary>First https line of yt-dlp's answer. Public for tests.</summary>
    public static string? ParseUrl(string output) =>
        output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("https://", StringComparison.Ordinal) && Uri.IsWellFormedUriString(l, UriKind.Absolute));

    /// <summary>When YouTube's address stops working ("expire=" in seconds), minus a safety margin. Public for tests.</summary>
    public static DateTime ExpiresAt(string url)
    {
        var m = System.Text.RegularExpressions.Regex.Match(url, @"[?&/]expire[=/](\d{9,11})");
        if (m.Success && long.TryParse(m.Groups[1].Value, out var s))
            return DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime - TimeSpan.FromMinutes(15);
        return DateTime.UtcNow + TimeSpan.FromHours(1);
    }

    /// <summary>Forgets a stream that stopped working.</summary>
    public void Forget(string videoId)
    {
        lock (_streams)
            foreach (var k in _streams.Where(kv => kv.Key == videoId || kv.Value.VideoId == videoId).Select(kv => kv.Key).ToList())
                _streams.Remove(k);
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] : s.Trim();
}

/// <summary>A downloaded song: its YouTube/SoundCloud id, length (seconds) and file.</summary>
public sealed record DownloadedAudio(string Id, double Duration, string Path);

/// <summary>A YouTube audio stream: the video, its real length (seconds, 0 if unknown), the address and when it expires.</summary>
public sealed record AudioStream(string VideoId, string Url, double Duration, DateTime Expires);
