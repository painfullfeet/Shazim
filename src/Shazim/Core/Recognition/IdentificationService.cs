using Shazim.Core.Audio;
using Shazim.Core.Interfaces;
using Shazim.Core.Logging;
using Shazim.Core.Models;
using Shazim.Core.Services;

namespace Shazim.Core.Recognition;

public enum IdentifyPhase { Listening, Searching }

public readonly record struct IdentifyProgress(IdentifyPhase Phase, TimeSpan Elapsed, TimeSpan MaxDuration, float Level);

public enum IdentifyOutcomeKind { Match, NoMatch, Silence, Error, Cancelled }

public sealed class IdentifyOutcome
{
    public IdentifyOutcomeKind Kind { get; init; }
    public Track? Track { get; init; }
    public string Message { get; init; } = "";
    public bool IsAuto { get; init; }

    /// <summary>The recognition service changed in a way this version does not understand: only an update helps.</summary>
    public bool ServiceChanged { get; init; }

    /// <summary>Source that heard the track (PC output or microphone name).</summary>
    public string SourceName { get; init; } = "";

    /// <summary>Application that was playing the track (PC sound only), e.g. "Spotify".</summary>
    public string? SourceApp { get; init; }

    /// <summary>Auto mode found a track already detected within the duplicate window (not recorded again).</summary>
    public bool IsDuplicate { get; init; }
    public TimeSpan Duration { get; init; }

    /// <summary>Offline: the signature was kept and will be sent when Internet is back.</summary>
    public bool Queued { get; init; }

    /// <summary>Where the song was when it was heard (for synced lyrics), if Shazam said.</summary>
    public Lyrics.PlaybackAnchor? Anchor { get; init; }
}

/// <param name="DeviceIds">One or more sources listened to at the same time (PC output and/or microphone).</param>
public sealed record IdentifyRequest(IReadOnlyList<string> DeviceIds, bool IsAuto, int MaxDurationMs = 12000, int DuplicateWindowMinutes = 15)
{
    public IdentifyRequest(string deviceId, bool IsAuto, int MaxDurationMs = 12000, int DuplicateWindowMinutes = 15)
        : this(new[] { deviceId }, IsAuto, MaxDurationMs, DuplicateWindowMinutes) { }

    /// <summary>Matches to drop (not saved, reported as "no match"), e.g. Shazim's own preview playing.</summary>
    public Func<string, bool>? IgnoreTrack { get; init; }
}

/// <summary>
/// Full identification pipeline: listen to every requested source at once, try to recognise
/// early (after 4 s), keep listening and retry with more audio (8 s, 12 s), then save the result.
/// </summary>
public class IdentificationService
{
    private static readonly TimeSpan SignatureWindow = TimeSpan.FromSeconds(ShazamSignature.MaxSeconds);
    private const float SilenceRms = 0.0012f; // about -58 dBFS

    private readonly IAudioCaptureService _capture;
    private readonly IMusicRecognitionService _recognition;
    private readonly LibraryService _library;
    private readonly DeduplicationService _dedup;
    private readonly ILogger<IdentificationService> _logger;
    private readonly PendingShazamService? _pending;

    public IdentificationService(IAudioCaptureService capture, IMusicRecognitionService recognition, LibraryService library,
        DeduplicationService dedup, ILogger<IdentificationService> logger, PendingShazamService? pending = null)
    {
        _pending = pending;
        _capture = capture;
        _recognition = recognition;
        _library = library;
        _dedup = dedup;
        _logger = logger;
    }

    /// <summary>Raised (on a worker thread) after a match was saved to the library.</summary>
    public event EventHandler<IdentifyOutcome>? TrackIdentified;

    /// <summary>Raised (on a worker thread) when the recognition service no longer understands Shazim's requests.</summary>
    public event EventHandler? ServiceChanged;

    public async Task<IdentifyOutcome> IdentifyAsync(IdentifyRequest request, IProgress<IdentifyProgress>? progress = null,
        CancellationToken ct = default)
    {
        var max = TimeSpan.FromMilliseconds(Math.Clamp(request.MaxDurationMs, 4000, 20000));
        var checkpoints = BuildCheckpoints(max);
        var started = DateTime.UtcNow;

        var sessions = new List<ICaptureSession>();
        var deviceOf = new Dictionary<ICaptureSession, string>();
        string? openError = null;
        try
        {
            foreach (var id in request.DeviceIds.Distinct())
            {
                try
                {
                    var session = await Task.Run(() => _capture.StartSession(id), ct).ConfigureAwait(false);
                    sessions.Add(session);
                    deviceOf[session] = id;
                }
                catch (AudioCaptureException ex) { openError = ex.Message; _logger.LogWarning("Source {Id} unavailable: {Message}", id, ex.Message); }
            }
        }
        catch (OperationCanceledException)
        {
            sessions.ForEach(s => s.Dispose());
            return new IdentifyOutcome { Kind = IdentifyOutcomeKind.Cancelled, IsAuto = request.IsAuto };
        }

        if (sessions.Count == 0)
            return new IdentifyOutcome { Kind = IdentifyOutcomeKind.Error, IsAuto = request.IsAuto, Message = openError ?? "Aucune source audio disponible." };

        try
        {
            RecognitionResult? lastResult = null;
            List<(ICaptureSession Session, AudioClip Clip)> lastAudible = new();
            bool heardSomething = false;
            var clock = sessions[0];

            for (int i = 0; i < checkpoints.Count; i++)
            {
                while (clock.Elapsed < checkpoints[i])
                {
                    progress?.Report(new IdentifyProgress(IdentifyPhase.Listening, clock.Elapsed, max, sessions.Max(s => s.Level)));
                    await Task.Delay(80, ct).ConfigureAwait(false);
                }

                // Every source that hears something is searched in parallel.
                var audible = sessions
                    .Select(s => (Session: s, Clip: s.Snapshot(SignatureWindow), At: DateTime.UtcNow))
                    .Where(x => x.Clip.Duration >= TimeSpan.FromSeconds(1.5) && AudioDsp.Rms(x.Clip.Samples) >= SilenceRms)
                    .ToList();
                if (audible.Count == 0)
                {
                    _logger.LogDebug("Checkpoint {Index}: silence on every source", i);
                    continue;
                }

                heardSomething = true;
                lastAudible = audible.Select(x => (x.Session, x.Clip)).ToList();
                progress?.Report(new IdentifyProgress(IdentifyPhase.Searching, clock.Elapsed, max, sessions.Max(s => s.Level)));

                var results = await Task.WhenAll(audible.Select(async x =>
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    RecognitionResult r;
                    try { r = await _recognition.IdentifyAsync(x.Clip, ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "Recognition crashed");
                        r = RecognitionResult.Failed(_recognition.ServiceName, CoreText.L("core.unexpected", "Erreur inattendue pendant la reconnaissance."));
                    }
                    _logger.LogInformation("{Source}: {Status} in {Ms} ms {Error}", x.Session.DeviceName, r.Status.ToString(),
                        watch.ElapsedMilliseconds, r.Error ?? "");
                    return (x.Session, Result: r, SampleStart: x.At - x.Clip.Duration);
                })).ConfigureAwait(false);

                var match = results.FirstOrDefault(r => r.Result.IsMatch && request.IgnoreTrack?.Invoke(r.Result.Track!.Id) != true);
                if (match.Result == null && results.Any(r => r.Result.IsMatch))
                    _logger.LogInformation("Match ignored (Shazim's own preview)");
                if (match.Result != null)
                {
                    var anchor = match.Result.MatchOffsetSeconds is { } offset
                        ? new Lyrics.PlaybackAnchor(match.Result.Track!.Id, offset, match.SampleStart)
                        : (Lyrics.PlaybackAnchor?)null;
                    var deviceId = deviceOf.GetValueOrDefault(match.Session);
                    var kind = SourceKinds.FromDeviceId(deviceId);
                    // Which app is playing it (PC sound), asked while the music is still on.
                    string? app = deviceId == null ? null : _capture.FindPlayingApp(deviceId);
                    return await SaveAsync(match.Result, request, match.Session.DeviceName, kind, DateTime.UtcNow - started, anchor, app).ConfigureAwait(false);
                }

                // A no-match wins (some source works); among errors, the most telling one.
                lastResult = results.Any(r => r.Result.Status == RecognitionStatus.NoMatch)
                    ? results.First(r => r.Result.Status == RecognitionStatus.NoMatch).Result
                    : results.Select(r => r.Result).OrderByDescending(r => r.ServiceChanged).ThenByDescending(r => r.IsFatal).First();

                // Network problems will not fix themselves in 4 seconds.
                if (lastResult.Status == RecognitionStatus.Error && IsFatal(lastResult))
                    break;
            }

            if (!heardSomething)
            {
                var names = string.Join(CoreText.L("core.and", " et "), sessions.Select(s => $"« {s.DeviceName} »"));
                return new IdentifyOutcome
                {
                    Kind = IdentifyOutcomeKind.Silence,
                    IsAuto = request.IsAuto,
                    Message = CoreText.F("core.silence", "Aucun son détecté sur {0}. Lancez une musique puis réessayez.", names)
                };
            }

            if (lastResult is { Status: RecognitionStatus.Error })
            {
                if (lastResult.ServiceChanged)
                {
                    try { ServiceChanged?.Invoke(this, EventArgs.Empty); }
                    catch (Exception ex) { _logger.LogError(ex, "ServiceChanged handler failed"); }
                }
                if (lastResult.IsOffline && KeepForLater(lastAudible, deviceOf, request.IsAuto))
                    return new IdentifyOutcome
                    {
                        Kind = IdentifyOutcomeKind.Error, IsAuto = request.IsAuto, Queued = true,
                        Message = CoreText.L("core.offline_kept", "Pas de connexion. Shazim a gardé l'empreinte du morceau et le cherchera dès le retour d'Internet.")
                    };
                return new IdentifyOutcome
                {
                    Kind = IdentifyOutcomeKind.Error, IsAuto = request.IsAuto, ServiceChanged = lastResult.ServiceChanged,
                    Message = lastResult.Error ?? CoreText.L("core.failed", "La reconnaissance a échoué.")
                };
            }

            return new IdentifyOutcome
            {
                Kind = IdentifyOutcomeKind.NoMatch, IsAuto = request.IsAuto,
                Message = CoreText.L("core.no_match", "Morceau introuvable. Réessayez pendant un passage plus caractéristique (refrain, mélodie).")
            };
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Identification cancelled after {Seconds:F1} s", (DateTime.UtcNow - started).TotalSeconds);
            return new IdentifyOutcome { Kind = IdentifyOutcomeKind.Cancelled, IsAuto = request.IsAuto };
        }
        finally
        {
            foreach (var s in sessions) s.Dispose();
        }
    }

    private static bool IsFatal(RecognitionResult result) => result.IsFatal;

    /// <summary>Offline: keeps the signature of the longest clip heard (never the audio) to send it later.</summary>
    private bool KeepForLater(List<(ICaptureSession Session, AudioClip Clip)> audible, Dictionary<ICaptureSession, string> deviceOf, bool isAuto)
    {
        if (_pending == null || audible.Count == 0) return false;
        try
        {
            var best = audible.OrderByDescending(x => x.Clip.Duration).First();
            var signature = ShazamSignature.FromClip(best.Clip);
            if (signature.PeakCount < 20) return false;
            var deviceId = deviceOf.GetValueOrDefault(best.Session);
            string? app = deviceId == null ? null : _capture.FindPlayingApp(deviceId);
            return _pending.Add(new PendingShazam
            {
                Signature = signature.ToDataUri(),
                SampleMs = signature.SampleMilliseconds,
                SourceName = string.IsNullOrEmpty(app) ? best.Session.DeviceName : $"{app} · {best.Session.DeviceName}",
                SourceKind = SourceKinds.FromDeviceId(deviceId),
                SourceApp = app,
                IsAuto = isAuto,
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Offline Shazam not kept: {Message}", ex.Message);
            return false;
        }
    }

    internal static List<TimeSpan> BuildCheckpoints(TimeSpan max)
    {
        var list = new List<TimeSpan>();
        for (var t = TimeSpan.FromSeconds(4); t < max; t += TimeSpan.FromSeconds(4))
            list.Add(t);
        list.Add(max);
        return list;
    }

    private async Task<IdentifyOutcome> SaveAsync(RecognitionResult result, IdentifyRequest request, string deviceName, string sourceKind,
        TimeSpan duration, Lyrics.PlaybackAnchor? anchor, string? app = null)
    {
        // History shows "Spotify · Haut-parleurs" when the app is known.
        string sourceName = string.IsNullOrEmpty(app) ? deviceName : $"{app} · {deviceName}";
        var track = result.Track!;
        _dedup.SetWindow(request.DuplicateWindowMinutes);
        bool duplicate = _dedup.IsDuplicate(track.Id);

        if (!(request.IsAuto && duplicate))
        {
            await _library.AddTrackAsync(track).ConfigureAwait(false);
            await _library.RecordDetectionAsync(track.Id, result.Confidence, sourceName, request.IsAuto, sourceKind, app ?? "").ConfigureAwait(false);
        }

        _logger.LogInformation("Identified {Artist} - {Title} on {Source} in {Seconds:F1} s (duplicate: {Dup})",
            track.Artist, track.Title, sourceName, duration.TotalSeconds, duplicate);

        var stored = await _library.GetTrackAsync(track.Id).ConfigureAwait(false) ?? track;
        var outcome = new IdentifyOutcome
        {
            Kind = IdentifyOutcomeKind.Match,
            Track = stored,
            IsAuto = request.IsAuto,
            SourceName = sourceName,
            SourceApp = app,
            IsDuplicate = request.IsAuto && duplicate,
            Duration = duration,
            Anchor = anchor
        };

        if (!outcome.IsDuplicate)
        {
            try { TrackIdentified?.Invoke(this, outcome); }
            catch (Exception ex) { _logger.LogError(ex, "TrackIdentified handler failed"); }
        }
        return outcome;
    }
}
