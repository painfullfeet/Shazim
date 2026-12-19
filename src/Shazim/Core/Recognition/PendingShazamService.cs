using System.Text.Json;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;
using Shazim.Core.Services;

namespace Shazim.Core.Recognition;

/// <summary>A Shazam made without Internet: the signature (never the audio) and where it was heard.</summary>
public sealed class PendingShazam
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime TakenUtc { get; set; } = DateTime.UtcNow;
    /// <summary>"data:audio/vnd.shazam.sig;base64,…", as sent to the service.</summary>
    public string Signature { get; set; } = "";
    public int SampleMs { get; set; }
    public string SourceName { get; set; } = "";
    public string SourceKind { get; set; } = "";
    public string? SourceApp { get; set; }
    public bool IsAuto { get; set; }
}

/// <summary>A pending Shazam that found its song once back online.</summary>
public sealed record PendingMatch(Track Track, PendingShazam From);

/// <summary>
/// Shazams made offline, kept in <c>pending.json</c> (signatures only, at most <see cref="MaxEntries"/>, for
/// <see cref="KeepFor"/>) and sent again when Internet is back. Found songs go to the library at the time
/// they were heard.
/// </summary>
public sealed class PendingShazamService
{
    public const int MaxEntries = 50;
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    /// <summary>Auto Shazim hears the same song several times while offline: one entry per this window.</summary>
    private static readonly TimeSpan AutoSpacing = TimeSpan.FromSeconds(50);
    /// <summary>Two pending Shazams of the same song this close are one listen.</summary>
    private static readonly TimeSpan SameListen = TimeSpan.FromMinutes(10);

    private readonly LibraryService _library;
    private readonly ILogger<PendingShazamService> _logger;
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<PendingShazam>? _items;

    public PendingShazamService(LibraryService library, ILogger<PendingShazamService> logger)
        : this(library, logger, Path.Combine(AppPaths.DataDirectory, "pending.json")) { }

    public PendingShazamService(LibraryService library, ILogger<PendingShazamService> logger, string file)
    {
        _library = library;
        _logger = logger;
        _file = file;
    }

    /// <summary>The number of pending Shazams changed.</summary>
    public event EventHandler? Changed;

    public int Count { get { lock (_lock) return Load().Count; } }
    private readonly object _lock = new();

    /// <summary>Keeps a Shazam for later. False when it was not kept (empty, or Auto Shazim already kept one just before).</summary>
    public bool Add(PendingShazam entry)
    {
        if (string.IsNullOrEmpty(entry.Signature) || entry.SampleMs <= 0) return false;
        lock (_lock)
        {
            var items = Load();
            if (entry.IsAuto && items.Any(i => i.IsAuto && Math.Abs((entry.TakenUtc - i.TakenUtc).TotalSeconds) < AutoSpacing.TotalSeconds)) return false;
            items.Add(entry);
            if (items.Count > MaxEntries) items.RemoveRange(0, items.Count - MaxEntries);
            Save(items);
        }
        _logger.LogInformation("Shazam kept for later (offline)");
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Sends the pending Shazams, oldest first. Stops at the first that still cannot reach the service (offline,
    /// busy, changed). Matches are saved in the library at the time they were heard; no-matches are dropped.
    /// </summary>
    public async Task<List<PendingMatch>> RetryAsync(ISignatureRecognizer recognizer, CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false)) return new(); // already retrying
        var found = new List<PendingMatch>();
        try
        {
            List<PendingShazam> todo;
            lock (_lock)
            {
                var items = Load();
                int before = items.Count;
                items.RemoveAll(i => DateTime.UtcNow - i.TakenUtc > KeepFor);
                if (items.Count != before) Save(items);
                todo = items.OrderBy(i => i.TakenUtc).ToList();
            }
            if (todo.Count == 0) return found;

            var seen = new List<(string TrackId, DateTime At)>();
            foreach (var entry in todo)
            {
                ct.ThrowIfCancellationRequested();
                var result = await recognizer.IdentifySignatureAsync(entry.Signature, entry.SampleMs, ct).ConfigureAwait(false);
                if (result.Status == RecognitionStatus.Error) break; // still offline, or the service is not answering: later
                if (result.IsMatch)
                {
                    var track = result.Track!;
                    bool sameListen = seen.Any(s => s.TrackId == track.Id && (entry.TakenUtc - s.At).Duration() < SameListen);
                    if (!sameListen)
                    {
                        await _library.AddTrackAsync(track).ConfigureAwait(false);
                        await _library.RecordDetectionAsync(track.Id, result.Confidence, entry.SourceName, entry.IsAuto, entry.SourceKind,
                            entry.SourceApp ?? "", entry.TakenUtc).ConfigureAwait(false);
                        found.Add(new PendingMatch(await _library.GetTrackAsync(track.Id).ConfigureAwait(false) ?? track, entry));
                    }
                    seen.Add((track.Id, entry.TakenUtc));
                }
                Remove(entry.Id);
            }
            if (found.Count > 0) _logger.LogInformation("{Count} offline Shazam(s) found", found.Count);
            return found;
        }
        finally { _gate.Release(); }
    }

    private void Remove(string id)
    {
        lock (_lock)
        {
            var items = Load();
            if (items.RemoveAll(i => i.Id == id) > 0) Save(items);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<PendingShazam> Load()
    {
        if (_items != null) return _items;
        try
        {
            if (File.Exists(_file)) _items = JsonSerializer.Deserialize<List<PendingShazam>>(File.ReadAllText(_file));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning("pending.json unreadable: {Message}", ex.Message);
        }
        _items = (_items ?? new()).Where(i => i != null && !string.IsNullOrEmpty(i.Signature)).ToList();
        return _items;
    }

    private void Save(List<PendingShazam> items)
    {
        try
        {
            if (items.Count == 0) { if (File.Exists(_file)) File.Delete(_file); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("pending.json not saved: {Message}", ex.Message);
        }
    }
}
