namespace Shazim.Core.Player;

/// <summary>
/// "Stop in 30 minutes" or "at the end of this song". Pure logic: the app asks <see cref="VolumeAt"/>
/// every second to fade the music out over the last seconds, then pauses when <see cref="IsDue"/>.
/// </summary>
public sealed class SleepTimer
{
    /// <summary>Length of the fade before the music stops.</summary>
    public static readonly TimeSpan Fade = TimeSpan.FromSeconds(10);
    public static readonly int[] Choices = { 5, 15, 30, 45, 60, 90, 120 };

    public DateTime? EndsAtUtc { get; private set; }
    public bool EndOfTrack { get; private set; }
    public bool IsActive => EndsAtUtc != null || EndOfTrack;

    public void StartMinutes(int minutes, DateTime utcNow)
    {
        EndsAtUtc = utcNow.AddMinutes(Math.Clamp(minutes, 1, 24 * 60));
        EndOfTrack = false;
    }

    public void StartEndOfTrack()
    {
        EndsAtUtc = null;
        EndOfTrack = true;
    }

    public void Cancel()
    {
        EndsAtUtc = null;
        EndOfTrack = false;
    }

    /// <summary>Time left, or null for "end of the song" and when off.</summary>
    public TimeSpan? Remaining(DateTime utcNow) =>
        EndsAtUtc is { } end ? (end - utcNow < TimeSpan.Zero ? TimeSpan.Zero : end - utcNow) : null;

    public bool IsDue(DateTime utcNow) => EndsAtUtc is { } end && utcNow >= end;

    /// <summary>1 until the last <see cref="Fade"/> seconds, then down to 0.</summary>
    public double VolumeAt(DateTime utcNow) =>
        Remaining(utcNow) is { } left && left < Fade ? Math.Clamp(left.TotalSeconds / Fade.TotalSeconds, 0, 1) : 1;

    /// <summary>"29:59", "1:05:00".</summary>
    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
