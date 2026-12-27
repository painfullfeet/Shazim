using Android.Graphics;

namespace Kelzik;

/// <summary>Covers for the lock screen and the widgets, which cannot fetch them by themselves.</summary>
public static class Pictures
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly Dictionary<string, Bitmap> Small = new();

    /// <summary>Null when there is none; never fails.</summary>
    public static Task<Bitmap?> LoadAsync(string url, int most) => Task.Run(async () =>
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return null;
        try
        {
            using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!r.IsSuccessStatusCode || r.Content.Headers.ContentLength > 15_000_000) return null;
            var bytes = await r.Content.ReadAsByteArrayAsync();
            var size = new BitmapFactory.Options { InJustDecodeBounds = true };
            BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, size);
            int less = 1;
            while (Math.Max(size.OutWidth, size.OutHeight) / less > most) less *= 2; // some covers are 3000 pixels wide
            return BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length, new BitmapFactory.Options { InSampleSize = less });
        }
        catch (Exception) { return null; } // no picture then
    });

    public static Bitmap? Kept(string url) => Small.GetValueOrDefault(url);

    /// <summary>For the widgets, drawn again and again: the last ones are kept. Main thread.</summary>
    public static async Task<Bitmap?> SmallAsync(string url)
    {
        if (await LoadAsync(url, 300) is not { } b) return null;
        if (Small.Count > 12) Small.Clear();
        return Small[url] = b;
    }
}
