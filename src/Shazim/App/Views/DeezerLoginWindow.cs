using System.Windows;
using Microsoft.Web.WebView2.Wpf;

namespace Shazim.App.Views;

/// <summary>
/// Deezer's own sign-in page, in the same browser profile as the player: once signed in, the
/// Deezer player inside Shazim plays full songs. Shazim never sees the password (Deezer's page).
/// </summary>
public sealed class DeezerLoginWindow : Window
{
    private static DeezerLoginWindow? _open;
    private readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(18, 18, 22) };

    private DeezerLoginWindow(string url)
    {
        Title = "Deezer";
        Width = 520;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = Application.Current?.MainWindow is { IsVisible: true } w ? w : null;
        Content = _web;
        Loaded += async (_, _) =>
        {
            try
            {
                await _web.EnsureCoreWebView2Async(await YouTubeHost.SharedEnvironmentAsync());
                _web.CoreWebView2.NewWindowRequested += (_, e) =>
                {
                    // Keep Deezer's own pages (social sign-in…) in this window.
                    e.Handled = true;
                    if (YouTubeHost.IsDeezer(e.Uri) || e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) _web.CoreWebView2.Navigate(e.Uri);
                };
                _web.CoreWebView2.Navigate(url);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Deezer");
                Close();
            }
        };
        Closed += (_, _) => _open = null;
    }

    /// <summary>Opens Deezer's sign-in (or the page Deezer asked for).</summary>
    public static void Open(string? url = null)
    {
        if (_open != null) { _open.Activate(); return; }
        if (url == null || !YouTubeHost.IsDeezer(url)) url = "https://www.deezer.com/login";
        _open = new DeezerLoginWindow(url);
        _open.Show();
    }
}
