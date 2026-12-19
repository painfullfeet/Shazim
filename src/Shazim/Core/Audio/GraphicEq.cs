namespace Shazim.Core.Audio;

/// <summary>
/// The user's own equaliser: ten sliders from 32 Hz to 16 kHz, -12 to +12 dB. Turns the slider
/// values into filter bands (low shelf, peaks, high shelf) for the audio engine.
/// </summary>
public static class GraphicEq
{
    public static readonly float[] Frequencies = { 32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
    public const double MaxDb = 12;

    /// <summary>Ten values within ±12 dB (missing ones at 0), whatever was stored.</summary>
    public static double[] Normalize(IReadOnlyList<double>? gains)
    {
        var result = new double[Frequencies.Length];
        if (gains == null) return result;
        for (int i = 0; i < result.Length && i < gains.Count; i++)
            result[i] = double.IsFinite(gains[i]) ? Math.Round(Math.Clamp(gains[i], -MaxDb, MaxDb), 1) : 0;
        return result;
    }

    /// <summary>(kind, frequency, Q, gain dB), same format as the presets; flat sliders give no band.</summary>
    public static (char Kind, float Freq, float Q, float Db)[] Bands(IReadOnlyList<double>? gains)
    {
        var g = Normalize(gains);
        var bands = new List<(char, float, float, float)>();
        for (int i = 0; i < g.Length; i++)
        {
            if (Math.Abs(g[i]) < 0.05) continue;
            char kind = i == 0 ? 'L' : i == g.Length - 1 ? 'H' : 'P';
            bands.Add((kind, Frequencies[i], kind == 'P' ? 1.4f : 0.7f, (float)g[i]));
        }
        return bands.ToArray();
    }

    /// <summary>"32", "1k", "16k" for the slider labels.</summary>
    public static string Label(float hz) => hz >= 1000 ? (hz / 1000).ToString(System.Globalization.CultureInfo.InvariantCulture) + "k" : hz.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
