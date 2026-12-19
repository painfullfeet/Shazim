using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Updates;

namespace Shazim.App.Services;

public enum UpdateCheckStatus { UpToDate, Available, Failed, Skipped }

public sealed record UpdateCheckResult(UpdateCheckStatus Status, ReleaseInfo? Release = null, string Message = "");

/// <summary>
/// Finds new versions on GitHub (public API, no token), downloads the installer, checks its
/// SHA-256 against the release's SHA256SUMS.txt and hands over to it ("--setup --quiet").
/// </summary>
public sealed class UpdateService
{
    public const string LatestReleaseUrl = "https://api.github.com/repos/painfullfeet/Shazim/releases/latest";
    private const string UserAgent = "Shazim-Updater";
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(20);

    private readonly IAppHttpClientFactory _http;
    private readonly SettingsService _settings;
    private readonly ILogger<UpdateService> _logger;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _verified = new(StringComparer.OrdinalIgnoreCase);

    public UpdateService(IAppHttpClientFactory http, SettingsService settings, ILogger<UpdateService> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>Key that must have signed SHA256SUMS.txt (the release key; replaced only by tests).</summary>
    public string TrustedPublicKey { get; set; } = UpdateTrust.PublicKey;

    public static Version CurrentVersion
    {
        get
        {
            var v = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>True when the automatic check is due (on, and not done in the last ~day).</summary>
    public bool AutoCheckDue()
    {
        var u = _settings.GetSettings().Updates;
        return u.AutoCheck && (u.LastCheckUtc is not { } last || DateTime.UtcNow - last > CheckEvery || last > DateTime.UtcNow);
    }

    /// <summary>
    /// Asks GitHub for the latest release. Never throws: offline, rate limits and odd answers
    /// give <see cref="UpdateCheckStatus.Failed"/> with a short message.
    /// </summary>
    public async Task<UpdateCheckResult> CheckAsync(bool manual, CancellationToken ct = default)
    {
        var s = _settings.GetSettings();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));

            using var response = await _http.CreateClient().SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                _logger.LogInformation("Update check: HTTP {Status}", code);
                return new UpdateCheckResult(UpdateCheckStatus.Failed, Message: code is 403 or 429
                    ? Loc.T("update.rate_limited") : Loc.F("update.http_error", code));
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            s.Updates.LastCheckUtc = DateTime.UtcNow;
            _settings.Save();

            var release = UpdateParser.ParseRelease(json);
            if (release == null || release.SetupAsset == null)
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            if (!UpdateParser.IsNewer(release.Version, CurrentVersion))
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, release);
            if (!manual && string.Equals(s.Updates.SkippedVersion, release.DisplayVersion, StringComparison.OrdinalIgnoreCase))
                return new UpdateCheckResult(UpdateCheckStatus.Skipped, release);

            _logger.LogInformation("Update available: {Version}", release.DisplayVersion);
            return new UpdateCheckResult(UpdateCheckStatus.Available, release);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, Message: Loc.T("update.offline"));
        }
        catch (HttpRequestException ex)
        {
            _logger.LogInformation("Update check offline: {Message}", ex.Message);
            return new UpdateCheckResult(UpdateCheckStatus.Failed, Message: Loc.T("update.offline"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Update check failed: {Message}", ex.Message);
            return new UpdateCheckResult(UpdateCheckStatus.Failed, Message: Loc.T("update.offline"));
        }
    }

    public void Skip(ReleaseInfo release)
    {
        _settings.GetSettings().Updates.SkippedVersion = release.DisplayVersion;
        _settings.Save();
    }

    /// <summary>
    /// Downloads the new Shazim.exe to a fresh %TEMP%\Shazim-Update-* folder and verifies it. Returns its path.
    /// The compressed portable .zip is preferred (about 2.5 times smaller than the uncompressed installer) when the
    /// signed checksums list it; the installer itself is the fallback. Either way, nothing runs unless the
    /// downloaded file matches the signed SHA256SUMS.txt.
    /// Throws <see cref="UpdateException"/> with a readable message on any problem.
    /// </summary>
    public async Task<string> DownloadAsync(ReleaseInfo release, IProgress<double>? progress, CancellationToken ct = default)
    {
        var setup = release.SetupAsset ?? throw new UpdateException(Loc.T("update.no_installer"));
        var sumsAsset = release.ChecksumAsset ?? throw new UpdateException(Loc.T("update.no_checksum"));
        var sigAsset = release.SignatureAsset ?? throw new UpdateException(Loc.T("update.bad_signature"));
        var client = _http.CreateClient();

        try
        {
            // 1. The expected checksums, signed with the release key (kept off GitHub).
            var sumsBytes = await GetBytesAsync(client, sumsAsset.DownloadUrl, 64 * 1024, ct).ConfigureAwait(false);
            var signature = System.Text.Encoding.ASCII.GetString(await GetBytesAsync(client, sigAsset.DownloadUrl, 4 * 1024, ct).ConfigureAwait(false));
            if (!UpdateTrust.VerifySignature(sumsBytes, signature, TrustedPublicKey))
            {
                _logger.LogWarning("Update rejected: bad signature");
                throw new UpdateException(Loc.T("update.bad_signature"));
            }
            var sums = System.Text.Encoding.UTF8.GetString(sumsBytes);

            // A fresh, unpredictable folder: nothing can be planted there in advance.
            var dir = Path.Combine(Path.GetTempPath(), "Shazim-Update-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)));
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, Path.GetFileName(setup.Name));

            var expected = UpdateParser.FindChecksum(sums, setup.Name) ?? throw new UpdateException(Loc.T("update.no_checksum"));

            // 2. The small package first, when its checksum is signed too. Its Shazim.exe is the installer, byte for
            //    byte (release.ps1 copies it), so the extracted file must match the installer's signed checksum.
            if (release.PortableAsset is { } zip && UpdateParser.FindChecksum(sums, zip.Name) is { } zipHash)
            {
                var zipPath = Path.Combine(dir, Path.GetFileName(zip.Name));
                try
                {
                    await DownloadVerifiedAsync(client, zip, zipHash, zipPath, progress, ct).ConfigureAwait(false);
                    var exeHash = await ExtractExeAsync(zipPath, target, ct).ConfigureAwait(false);
                    if (!string.Equals(exeHash, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDelete(target);
                        throw new InvalidDataException("Shazim.exe in the package differs from the signed installer");
                    }
                    _verified[Path.GetFullPath(target)] = expected;
                    progress?.Report(1);
                    _logger.LogInformation("Update downloaded from the compressed package ({Size} MB)", zip.Size >> 20);
                    return target;
                }
                catch (Exception ex) when (ex is InvalidDataException or HttpRequestException)
                {
                    // An odd or unreachable package: the installer is always there to fall back on.
                    _logger.LogWarning("Update package unusable, downloading the installer: {Message}", ex.Message);
                    progress?.Report(0);
                }
                finally
                {
                    TryDelete(zipPath);
                    TryDelete(target + ".part");
                }
            }

            // 3. The installer.
            await DownloadVerifiedAsync(client, setup, expected, target, progress, ct).ConfigureAwait(false);
            _verified[Path.GetFullPath(target)] = expected;
            progress?.Report(1);
            return target;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("Update download failed: {Message}", ex.Message);
            throw new UpdateException(Loc.T("update.download_failed"));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException(Loc.T("update.download_failed"));
        }
        catch (IOException ex)
        {
            _logger.LogWarning("Update download failed: {Message}", ex.Message);
            throw new UpdateException(Loc.T("update.download_failed"));
        }
    }

    private const long MaxDownload = 1L << 30;

    /// <summary>Downloads <paramref name="asset"/> to <paramref name="target"/> with progress; refuses a checksum mismatch.</summary>
    private async Task<string> DownloadVerifiedAsync(HttpClient client, ReleaseAsset asset, string expected, string target,
        IProgress<double>? progress, CancellationToken ct)
    {
        var partial = target + ".part";
        if (asset.Size > MaxDownload) throw new UpdateException(Loc.T("update.download_failed"));
        using (var request = Get(asset.DownloadUrl))
        using (var timeout = Timeout(ct, 600))
        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? asset.Size;
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            var buffer = new byte[1 << 16];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                done += read;
                if (done > MaxDownload) throw new IOException("download too large");
                if (total > 0) progress?.Report(Math.Min(1, (double)done / total));
            }
        }

        // Refuse anything that does not match the published checksum.
        var actual = await UpdateParser.HashFileAsync(partial, ct).ConfigureAwait(false);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(partial);
            _logger.LogWarning("Update rejected: checksum mismatch ({Name})", asset.Name);
            throw new UpdateException(Loc.T("update.bad_checksum"));
        }
        TryDelete(target);
        File.Move(partial, target);
        return target;
    }

    /// <summary>
    /// Takes Shazim.exe out of the verified portable package and returns its SHA-256 (checked again by
    /// <see cref="Install"/> right before it starts). Throws <see cref="InvalidDataException"/> for an unexpected archive.
    /// </summary>
    internal static async Task<string> ExtractExeAsync(string zipPath, string target, CancellationToken ct)
    {
        using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
        {
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals("Shazim.exe", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("Shazim.exe missing from the package");
            if (entry.Length <= 0 || entry.Length > MaxDownload) throw new InvalidDataException("unexpected Shazim.exe size");
            var partial = target + ".part";
            await using (var input = entry.Open())
            await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                // Bounded copy: the size in the archive header is not trusted on its own.
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > entry.Length) throw new InvalidDataException("Shazim.exe larger than announced");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }
            TryDelete(target);
            File.Move(partial, target);
        }
        return await UpdateParser.HashFileAsync(target, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the verified installer quietly; it replaces Shazim and starts it again.
    /// The file is hashed again while held open without write/delete sharing, so it cannot be
    /// swapped between the check and the start.
    /// </summary>
    public void Install(string installerPath)
    {
        if (!_verified.TryGetValue(Path.GetFullPath(installerPath), out var expectedSha256))
            throw new UpdateException(Loc.T("update.bad_checksum"));
        using var guard = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var actual = Convert.ToHexString(sha.ComputeHash(guard)).ToLowerInvariant();
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException(Loc.T("update.bad_checksum"));
        }
        if (Core.AppPaths.IsPortable)
        {
            // Portable: no installer. Once Shazim has closed, the new exe replaces this one in its
            // folder and starts again; the data next to it is untouched.
            var current = Environment.ProcessPath ?? Path.Combine(Core.AppPaths.AppDirectory, "Shazim.exe");
            _logger.LogInformation("Replacing the portable exe for the update");
            var cmd = $"/c ping 127.0.0.1 -n 4 > nul & copy /y \"{installerPath}\" \"{current}\" > nul & start \"\" \"{current}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", cmd) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Core.AppPaths.AppDirectory });
            return;
        }
        _logger.LogInformation("Starting the installer for the update");
        Process.Start(new ProcessStartInfo(installerPath, "--setup --quiet")
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(installerPath)!
        });
    }

    private static async Task<byte[]> GetBytesAsync(HttpClient client, string url, int maxBytes, CancellationToken ct)
    {
        using var request = Get(url);
        using var timeout = Timeout(ct, 20);
        using var r = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength > maxBytes) throw new IOException("file too large");
        var bytes = await r.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        if (bytes.Length > maxBytes) throw new IOException("file too large");
        return bytes;
    }

    private static HttpRequestMessage Get(string url)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        r.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        return r;
    }

    private static CancellationTokenSource Timeout(CancellationToken ct, int seconds)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        return cts;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

public sealed class UpdateException : Exception
{
    public UpdateException(string message) : base(message) { }
}
