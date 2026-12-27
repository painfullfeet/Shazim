using System.Text.Json;
using Shazim.Core.Catalog;
using Shazim.Core.Interfaces;
using Shazim.Core.Models;

namespace Kelzik;

/// <summary>Free songs kept on the phone, as plain MP3 files that the phone's own file app shows too. Thread-safe.</summary>
public sealed class Downloads(IAppHttpClientFactory http, string index, Func<string> folder, Action<string> added)
{
    public sealed record Kept(Track Track, string File, long Size, DateTime AddedUtc);

    private const long MaxSize = 300_000_000;
    private readonly object _lock = new();
    private readonly Dictionary<string, (double Progress, CancellationTokenSource Cancel)> _running = new();
    private List<Kept>? _all;

    /// <summary>A song started, progressed, finished or went away: its id.</summary>
    public event Action<string>? Changed;

    public List<Kept> All() { lock (_lock) return Load().Where(k => File.Exists(k.File)).OrderByDescending(k => k.AddedUtc).ToList(); }
    public string? FileOf(string id) { lock (_lock) return Load().FirstOrDefault(k => k.Track.Id == id) is { } k && File.Exists(k.File) ? k.File : null; }
    public double? ProgressOf(string id) { lock (_lock) return _running.TryGetValue(id, out var r) ? r.Progress : null; }

    /// <summary>Downloads, cancels the download or deletes the file, by what the song is at.</summary>
    public async Task ToggleAsync(Track track)
    {
        var cancel = new CancellationTokenSource();
        lock (_lock)
        {
            if (_running.TryGetValue(track.Id, out var now)) { now.Cancel.Cancel(); return; }
            if (FileOf(track.Id) is { } kept)
            {
                File.Delete(kept);
                Load().RemoveAll(k => k.Track.Id == track.Id);
                Save();
                Changed?.Invoke(track.Id);
                return;
            }
            if (!FreeMusicService.CanDownload(track) || !Uri.TryCreate(track.PreviewUrl, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Not free to keep");
            _running[track.Id] = (0, cancel);
        }
        Changed?.Invoke(track.Id);
        var name = string.Concat($"{track.Artist} - {track.Title}".Select(c => Path.GetInvalidFileNameChars().Contains(c) || "\\/:*?\"<>|".Contains(c) ? ' ' : c)).Trim(' ', '.', '-');
        if (name.Length > 90) name = name[..90].Trim();
        var file = Path.Combine(folder(), (name.Length > 0 ? name : "Kelzik") + ".mp3");
        for (int n = 2; File.Exists(file); n++) file = Path.Combine(folder(), $"{name} ({n}).mp3");
        var part = Path.Combine(folder(), $".{Guid.NewGuid():N}.part");
        try
        {
            using var r = await http.CreateClient().GetAsync(track.PreviewUrl, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
            r.EnsureSuccessStatusCode();
            long size = r.Content.Headers.ContentLength ?? 0, done = 0;
            await using (var from = await r.Content.ReadAsStreamAsync(cancel.Token))
            await using (var to = File.Create(part))
            {
                var buffer = new byte[81920];
                var told = DateTime.UtcNow;
                while (true)
                {
                    using var stuck = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
                    stuck.CancelAfter(TimeSpan.FromSeconds(30));
                    int n = await from.ReadAsync(buffer, stuck.Token);
                    if (n == 0) break;
                    if ((done += n) > MaxSize) throw new IOException("too big");
                    await to.WriteAsync(buffer.AsMemory(0, n), cancel.Token);
                    if (size <= 0 || DateTime.UtcNow - told < TimeSpan.FromMilliseconds(400)) continue;
                    told = DateTime.UtcNow;
                    lock (_lock) _running[track.Id] = ((double)done / size, cancel);
                    Changed?.Invoke(track.Id);
                }
            }
            if (done < 1000 || size > 0 && done < size) throw new IOException("cut short");
            File.Move(part, file);
            lock (_lock) { Load().Add(new(track, file, done, DateTime.UtcNow)); Save(); }
            added(file);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { } // the user's own wish
        finally
        {
            lock (_lock) _running.Remove(track.Id);
            try { File.Delete(part); } catch (IOException) { }
            Changed?.Invoke(track.Id);
        }
    }

    private List<Kept> Load()
    {
        if (_all != null) return _all;
        try { _all = File.Exists(index) ? JsonSerializer.Deserialize<List<Kept>>(File.ReadAllText(index)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        return _all ??= new();
    }

    private void Save()
    {
        File.WriteAllText(index + ".tmp", JsonSerializer.Serialize(_all));
        File.Move(index + ".tmp", index, overwrite: true);
    }
}
