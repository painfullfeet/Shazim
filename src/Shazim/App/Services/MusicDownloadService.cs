using System.IO;
using System.Net.Http;
using Shazim.Core.Models;
using Shazim.Core.Video;

namespace Shazim.App.Services;

/// <summary>
/// Saves songs into "Documents\Shazim" as "Artist - Title.m4a" (or .mp3), with title, artist,
/// album, year, genre and cover written in the file, so any music app can use them. The audio
/// comes from the download cache (yt-dlp: YouTube, then SoundCloud) or the user's own file.
/// </summary>
public sealed class MusicDownloadService
{
    private static readonly Core.Logging.ILogger<MusicDownloadService> Log = new Core.Services.FileLogger<MusicDownloadService>();
    private readonly AudioCacheService _cache;
    private readonly SettingsService _settings;
    private readonly Core.Interfaces.IAppHttpClientFactory _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _busy = new();

    public MusicDownloadService(AudioCacheService cache, SettingsService settings, Core.Interfaces.IAppHttpClientFactory http)
    {
        _cache = cache;
        _settings = settings;
        _http = http;
    }

    /// <summary>Raised (any thread) when a song was saved, or failed: (track, saved file or null).</summary>
    public event Action<Track, string?>? Finished;

    /// <summary>Documents\Shazim, or "Music" next to Shazim.exe in portable mode.</summary>
    public static string Folder => Core.AppPaths.IsPortable
        ? Path.Combine(Core.AppPaths.AppDirectory, "Music")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Shazim");

    /// <summary>"Artist - Title" safe for a file name. Public for tests.</summary>
    public static string FileBase(Track t)
    {
        var name = $"{Core.Services.TrackExtrasService.MainArtist(t.Artist)} - {Core.Services.TrackExtrasService.CleanTitle(t.Title)}";
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        return name.Length > 120 ? name[..120] : name;
    }

    /// <summary>The saved file for this track, or null.</summary>
    public static string? Existing(Track t)
    {
        foreach (var ext in new[] { ".m4a", ".mp3" })
        {
            var p = Path.Combine(Folder, FileBase(t) + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public bool IsBusy(Track t) { lock (_busy) return _busy.Contains(FileBase(t)); }

    /// <summary>Downloads (if needed) and saves the song in Documents\Shazim. Returns the file, or null.</summary>
    public async Task<string?> SaveAsync(Track t)
    {
        if (Existing(t) is { } done) return done;
        var key = FileBase(t);
        lock (_busy) if (!_busy.Add(key)) return null;
        string? result = null;
        try
        {
            var audio = await _cache.EnsureAsync(t);
            if (audio == null || !File.Exists(audio.Path)) return null;
            await _gate.WaitAsync();
            try
            {
                Directory.CreateDirectory(Folder);
                var target = Path.Combine(Folder, key + Path.GetExtension(audio.Path).ToLowerInvariant());
                File.Copy(audio.Path, target, overwrite: true);
                await TagAsync(target, t);
                result = target;
                Log.LogInformation("Saved {File}", Path.GetFileName(target));
            }
            finally { _gate.Release(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            Log.LogWarning("Song not saved: {Message}", ex.Message);
        }
        finally
        {
            lock (_busy) _busy.Remove(key);
            Finished?.Invoke(t, result);
        }
        return result;
    }

    /// <summary>Saves the songs that are not saved yet, one after the other (no wait).</summary>
    public void SaveMany(IEnumerable<Track> tracks)
    {
        var list = tracks.Where(t => Existing(t) == null).ToList();
        _ = Task.Run(async () => { foreach (var t in list) await SaveAsync(t); });
    }

    private async Task TagAsync(string path, Track t)
    {
        try
        {
            byte[]? cover = null;
            if (t.AlbumArtUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    cover = await _http.CreateClient().GetByteArrayAsync(t.AlbumArtUrl.Replace("100x100", "600x600"), cts.Token);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
            }
            using var file = TagLib.File.Create(path);
            file.Tag.Title = Core.Services.TrackExtrasService.CleanTitle(t.Title) is { Length: > 0 } title ? t.Title : t.Title;
            file.Tag.Performers = new[] { t.Artist };
            file.Tag.AlbumArtists = new[] { Core.Services.TrackExtrasService.MainArtist(t.Artist) };
            if (!string.IsNullOrWhiteSpace(t.Album)) file.Tag.Album = t.Album;
            if (uint.TryParse(t.ReleaseYear, out var year)) file.Tag.Year = year;
            if (!string.IsNullOrWhiteSpace(t.Genre)) file.Tag.Genres = new[] { t.Genre };
            file.Tag.Comment = "Shazim";
            if (cover is { Length: > 100 })
                file.Tag.Pictures = new TagLib.IPicture[] { new TagLib.Picture(new TagLib.ByteVector(cover)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/jpeg" } };
            file.Save();
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or TagLib.UnsupportedFormatException or IOException or NotImplementedException)
        {
            Log.LogInformation("Tags not written: {Message}", ex.Message);
        }
    }
}
