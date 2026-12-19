namespace Shazim.Core.Player;

/// <summary>
/// "DJ transitions": when both songs have a known tempo close enough, the crossfade lasts a whole number
/// of bars (4 beats each) of the outgoing song, so the fade starts and ends on the beat instead of mid-bar.
/// </summary>
public static class DjTransition
{
    /// <summary>Tempos further apart than this (after allowing half/double time) are not matched.</summary>
    public const double MaxGap = 0.08;

    /// <summary>True when the two tempos can be matched (same tempo, or one is about double the other).</summary>
    public static bool Compatible(double bpmOut, double bpmIn)
    {
        if (bpmOut <= 30 || bpmIn <= 30) return false;
        foreach (var f in new[] { 1.0, 2.0, 0.5 })
            if (Math.Abs(bpmIn * f - bpmOut) / bpmOut <= MaxGap) return true;
        return false;
    }

    /// <summary>
    /// The crossfade length: <paramref name="baseSeconds"/> rounded to whole bars of the outgoing song when
    /// the tempos match, else unchanged. Stays between 1 and 12 seconds.
    /// </summary>
    public static double Seconds(double baseSeconds, double? bpmOut, double? bpmIn)
    {
        if (bpmOut is not { } a || bpmIn is not { } b || !Compatible(a, b)) return baseSeconds;
        double bar = 4 * 60.0 / a;
        int bars = Math.Max(1, (int)Math.Round(baseSeconds / bar));
        while (bars > 1 && bars * bar > 12) bars--;
        return Math.Clamp(bars * bar, 1, 12);
    }
}
