using System.Windows;

namespace Shazim.App.Infrastructure;

/// <summary>How lyrics look everywhere (track page, big player, widget): text size and alignment.</summary>
public static class LyricsLook
{
    public const string Small = "small", Normal = "normal", Large = "large", Huge = "huge";
    public static string[] Sizes => LyricsSettings.Sizes;

    public const string Left = "left", Center = "center";
    public static string[] Alignments => LyricsSettings.Alignments;

    /// <summary>Factor applied to the usual font sizes.</summary>
    public static double Scale(string? size) => size switch
    {
        Small => 0.85,
        Large => 1.2,
        Huge => 1.45,
        _ => 1.0
    };

    public static TextAlignment Alignment(string? align) => align == Center ? TextAlignment.Center : TextAlignment.Left;
}
