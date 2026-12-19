using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Shazim.Core.Interfaces;
using Shazim.Core.Models;

namespace Shazim.App.Infrastructure;

/// <summary>
/// "Share as an image": a 1080×1350 picture (cover, title, artist, one lyric line) made on the PC,
/// copied to the clipboard and saved in Pictures\Shazim. Nothing is uploaded.
/// </summary>
public static class ShareCard
{
    public const int Width = 1080, Height = 1350;

    /// <summary>Draws the card. Must run on the UI thread.</summary>
    public static async Task<BitmapSource> RenderAsync(Track track, string? quote, IAppHttpClientFactory http, CancellationToken ct = default)
    {
        var cover = await LoadCoverAsync(track.AlbumArtUrl, http, ct);
        var accent = (Application.Current.TryFindResource("WaveBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x7C, 0x6C, 0xF2);

        var root = new Grid { Width = Width, Height = Height, ClipToBounds = true };
        // Background: the cover, very blurred, darkened at the bottom so the text stays readable.
        if (cover != null)
        {
            root.Children.Add(new Image
            {
                Source = cover, Stretch = Stretch.UniformToFill,
                Effect = new BlurEffect { Radius = 90, KernelType = KernelType.Gaussian },
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1.35, 1.35),
            });
        }
        else
        {
            root.Background = new LinearGradientBrush(accent, Color.FromRgb(0x12, 0x10, 0x1C), 60);
        }
        root.Children.Add(new Border
        {
            Background = new LinearGradientBrush(
                new GradientStopCollection { new(Color.FromArgb(0x55, 0, 0, 0), 0), new(Color.FromArgb(0x88, 0, 0, 0), 0.45), new(Color.FromArgb(0xE0, 0, 0, 0), 1) },
                90),
        });

        var display = (FontFamily)Application.Current.FindResource("DisplayFont");
        var body = (FontFamily)Application.Current.FindResource("BodyFont");
        var stack = new StackPanel { Margin = new Thickness(96, 100, 96, 0) };

        var art = new Border
        {
            Width = 700, Height = 700, CornerRadius = new CornerRadius(30), HorizontalAlignment = HorizontalAlignment.Center,
            Background = cover != null ? new ImageBrush(cover) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)),
            Effect = new DropShadowEffect { BlurRadius = 60, ShadowDepth = 18, Opacity = 0.55, Color = Colors.Black },
        };
        if (cover == null)
            art.Child = new TextBlock
            {
                Text = ArtInitial.Of(track), FontFamily = display, FontSize = 260, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.9,
            };
        stack.Children.Add(art);

        stack.Children.Add(Text(track.DisplayTitle, display, 62, FontWeights.Bold, 1.0, new Thickness(0, 56, 0, 0), lines: 2));
        stack.Children.Add(Text(track.DisplayArtist, body, 38, FontWeights.SemiBold, 0.78, new Thickness(0, 10, 0, 0), lines: 1));
        if (!string.IsNullOrWhiteSpace(quote))
        {
            var q = Text(Loc.F("share.quote", quote), body, 36, FontWeights.Normal, 0.95, new Thickness(0, 36, 0, 0), lines: 3);
            q.FontStyle = FontStyles.Italic;
            stack.Children.Add(new Border
            {
                BorderBrush = new SolidColorBrush(accent), BorderThickness = new Thickness(6, 0, 0, 0), Padding = new Thickness(26, 0, 0, 4),
                Margin = new Thickness(0, 34, 0, 0), Child = q,
            });
            q.Margin = new Thickness(0);
        }
        root.Children.Add(stack);

        // Signature at the bottom.
        var mark = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(96, 0, 96, 64), Opacity = 0.85 };
        if (Brand.Logo is { } logo) mark.Children.Add(new Image { Source = logo, Width = 46, Height = 46, Margin = new Thickness(0, 0, 14, 0) });
        mark.Children.Add(new TextBlock { Text = "Shazim", FontFamily = display, FontSize = 32, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(mark);

        root.Measure(new Size(Width, Height));
        root.Arrange(new Rect(0, 0, Width, Height));
        root.UpdateLayout();
        var bmp = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Saves the card as a PNG in Pictures\Shazim (a number is added when the name is taken); returns the file.</summary>
    public static string Save(BitmapSource card, Track track)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Shazim");
        Directory.CreateDirectory(dir);
        var name = Core.Social.ShareCardText.FileName(track);
        var file = Path.Combine(dir, name);
        for (int i = 2; File.Exists(file) && i < 1000; i++)
            file = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + $" ({i}).png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(card));
        using var stream = File.Create(file);
        encoder.Save(stream);
        return file;
    }

    private static TextBlock Text(string text, FontFamily font, double size, FontWeight weight, double opacity, Thickness margin, int lines) => new()
    {
        Text = text, FontFamily = font, FontSize = size, FontWeight = weight, Foreground = Brushes.White, Opacity = opacity, Margin = margin,
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = size * 1.34 * lines,
        LineHeight = size * 1.28, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
    };

    /// <summary>The cover in good size (https only), or null when there is none or the network fails.</summary>
    private static async Task<BitmapImage?> LoadCoverAsync(string url, IAppHttpClientFactory http, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var bytes = await http.CreateClient().GetByteArrayAsync(ArtworkConverter.SizedUrl(url, 800), timeout.Token);
            if (bytes.Length > 15 * 1024 * 1024) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or NotSupportedException or IOException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}
