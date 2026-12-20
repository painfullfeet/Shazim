using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Shazim.App;

/// <summary>
/// Lyrics over everything, low on the screen, like subtitles: the line being sung and the next one.
/// Mouse clicks go through it to the windows below, and it never takes the focus.
/// </summary>
public sealed class DesktopLyricsWindow : Window
{
    private const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    private readonly TextBlock _now;
    private readonly TextBlock _next;

    public DesktopLyricsWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        IsHitTestVisible = false;
        Title = "Shazim lyrics";

        var shadow = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = 0.95, Color = Colors.Black };
        _now = new TextBlock
        {
            FontSize = 34, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        _next = new TextBlock
        {
            FontSize = 22, Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)), TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        };
        _now.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        _next.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        // The shadow sits on the panel: the line animation swaps the text's own Effect (and clears it after).
        Content = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Effect = shadow, Children = { _now, _next } };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
        Place();
        SystemParameters.StaticPropertyChanged += (_, e) => { if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.BeginInvoke(Place); };
    }

    /// <summary>Bottom of the main screen, above the taskbar, most of its width.</summary>
    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Max(400, area.Width * 0.7);
        Height = 190;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Bottom - Height - 40;
    }

    /// <summary>Shows a line and the next one (empty strings hide the text).</summary>
    public void Show(string now, string next, double scale)
    {
        _now.FontSize = 34 * scale;
        _next.FontSize = 22 * scale;
        if (_now.Text != now) { _now.Text = now; if (!Infrastructure.Shell.ReduceMotion) Infrastructure.LyricFx.Enter(_now, 0.94, 10); }
        _next.Text = next;
    }
}
