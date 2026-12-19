using System.Windows;
using System.Windows.Controls;
using Shazim.Core.Lyrics;

namespace Shazim.App.Infrastructure;

/// <summary>The small line under a lyric: its romanization and/or translation, as the settings ask.</summary>
public static class LyricsExtrasView
{
    public static bool Wanted(string mode) => mode is "translation" or "romanization" or "both";

    /// <summary>Language the lyrics are translated into: the app's.</summary>
    public static string TargetLanguage() => Loc.Instance.Culture.TwoLetterISOLanguageName;

    /// <summary>The text for line <paramref name="i"/>, or null when there is nothing to add.</summary>
    public static string? Text(LyricsExtras extras, string mode, int i)
    {
        string? roman = mode is "romanization" or "both" && i < extras.Romanized.Count ? extras.Romanized[i] : null;
        string? trans = mode is "translation" or "both" && i < extras.Translations.Count ? extras.Translations[i] : null;
        var parts = new[] { roman, trans }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count == 0 ? null : string.Join("\n", parts);
    }

    public static TextBlock Make(string text, double fontSize, TextAlignment align, Thickness margin)
    {
        var t = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = fontSize, TextAlignment = align,
            Margin = margin, Opacity = 0.72, IsHitTestVisible = false
        };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, "MistBrush");
        return t;
    }
}
