namespace Shazim.Core.Models;

public record ExternalLink(string Platform, string Url, string DisplayName);

public enum RecognitionStatus
{
    Match,
    NoMatch,
    Error
}

/// <summary>Result of one recognition request against one provider.</summary>
public class RecognitionResult
{
    public RecognitionStatus Status { get; init; }
    public Track? Track { get; init; }
    public float Confidence { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string? Error { get; init; }

    /// <summary>Shazam may ask the client to retry after this delay with more audio.</summary>
    public int? RetryAfterMs { get; init; }

    public bool IsMatch => Status == RecognitionStatus.Match && Track != null;

    /// <summary>Where the sample starts in the track, in seconds (Shazam's matches[0].offset).</summary>
    public double? MatchOffsetSeconds { get; init; }

    public static RecognitionResult NoMatch(string provider, int? retryMs = null) =>
        new() { Status = RecognitionStatus.NoMatch, Provider = provider, RetryAfterMs = retryMs };

    /// <summary>The error will not go away by retrying a few seconds later (offline, rate limited).</summary>
    public bool IsFatal { get; init; }

    public static RecognitionResult Failed(string provider, string error, bool fatal = false) =>
        new() { Status = RecognitionStatus.Error, Provider = provider, Error = error, IsFatal = fatal };

    /// <summary>The service could not be reached (no Internet, no answer): the request can be sent again later.</summary>
    public bool IsOffline { get; init; }

    public static RecognitionResult Unreachable(string provider, string error) =>
        new() { Status = RecognitionStatus.Error, Provider = provider, Error = error, IsFatal = true, IsOffline = true };

    /// <summary>
    /// The service answered in a way Shazim does not understand (unknown address, new response format):
    /// retrying will not help, only a Shazim update will.
    /// </summary>
    public bool ServiceChanged { get; init; }

    public static RecognitionResult ChangedService(string provider) => new()
    {
        Status = RecognitionStatus.Error, Provider = provider, IsFatal = true, ServiceChanged = true,
        Error = CoreText.L("core.service_changed",
            "Le service de reconnaissance a changé et Shazim ne le comprend plus. Une mise à jour de Shazim corrigera le problème.")
    };

    public static RecognitionResult Matched(string provider, Track track, float confidence) =>
        new() { Status = RecognitionStatus.Match, Provider = provider, Track = track, Confidence = confidence };
}
