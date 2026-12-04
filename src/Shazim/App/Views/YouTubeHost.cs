using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Shazim.Core.Video;

namespace Shazim.App.Views;

/// <summary>
/// The official YouTube embedded player (IFrame API) in a WebView2. Shazim never downloads or
/// extracts the audio: YouTube streams it, with its own controls, ads and rules. The page is served
/// from a local virtual host so YouTube gets a proper origin.
/// </summary>
public sealed class YouTubeHost : Border
{
    // A reserved name (.localhost): never a real site, but a proper https origin for YouTube.
    private const string Host = "player.shazim.localhost";
    private static readonly Core.Logging.ILogger<YouTubeHost> Log = new Core.Services.FileLogger<YouTubeHost>();
    private readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.Black };
    private Task? _init;
    private bool _pageReady;
    private (string Id, double Start, int Volume)? _pending;

    /// <summary>YouTube player state: -1 unstarted, 0 ended, 1 playing, 2 paused, 3 buffering, 5 cued.</summary>
    public event Action<int>? StateChanged;
    public event Action<double, double>? TimeChanged;
    /// <summary>YouTube error code (2 bad id, 5 HTML5, 100 removed, 101/150 embedding refused), or -1 when the player cannot start.</summary>
    public event Action<int>? Failed;

    public YouTubeHost()
    {
        Background = System.Windows.Media.Brushes.Black;
        Child = _web;
    }

    public bool IsAvailable { get; private set; } = true;

    public Task EnsureReadyAsync() => _init ??= InitAsync();

    private async Task InitAsync()
    {
        try
        {
            var dataDir = Path.Combine(Core.AppPaths.DataDirectory, "webview");
            var pageDir = Path.Combine(dataDir, "page");
            Directory.CreateDirectory(pageDir);
            await File.WriteAllTextAsync(Path.Combine(pageDir, "player.html"), Page);

            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir, options);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, pageDir, CoreWebView2HostResourceAccessKind.DenyCors);

            // Links in the player (YouTube logo, title) open in the user's browser, never inside Shazim.
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (IsYouTube(e.Uri)) Infrastructure.Shell.Open(e.Uri);
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    if (IsYouTube(e.Uri)) Infrastructure.Shell.Open(e.Uri);
                }
            };
            core.WebMessageReceived += OnMessage;
            core.Navigate($"https://{Host}/player.html");
        }
        catch (Exception ex)
        {
            // No WebView2 runtime (very old Windows 10) or blocked: the player falls back to previews.
            Log.LogError(ex, "WebView2 unavailable");
            IsAvailable = false;
            Failed?.Invoke(-1);
        }
    }

    private static bool IsYouTube(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        (u.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
         u.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase));

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            switch (root.GetProperty("t").GetString())
            {
                case "ready":
                    _pageReady = true;
                    if (_pending is { } p) { _pending = null; Load(p.Id, p.Start, p.Volume); }
                    break;
                case "state": StateChanged?.Invoke(root.GetProperty("s").GetInt32()); break;
                case "time": TimeChanged?.Invoke(root.GetProperty("p").GetDouble(), root.GetProperty("d").GetDouble()); break;
                case "error": Failed?.Invoke(root.GetProperty("c").GetInt32()); break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) { }
    }

    /// <summary>Loads and plays a video. <paramref name="volume"/> is 0..100.</summary>
    public async void Load(string videoId, double startSeconds, int volume)
    {
        if (!YouTubeVideoService.IsVideoId(videoId)) { Failed?.Invoke(2); return; }
        await EnsureReadyAsync();
        if (!IsAvailable) return;
        if (!_pageReady) { _pending = (videoId, startSeconds, volume); return; }
        Run(string.Create(CultureInfo.InvariantCulture, $"load('{videoId}',{Math.Max(0, startSeconds):0.##},{Math.Clamp(volume, 0, 100)})"));
    }

    public void Play() => Run("player&&player.playVideo()");
    public void Pause() => Run("player&&player.pauseVideo()");
    public void Stop() { _pending = null; Run("player&&player.stopVideo&&player.stopVideo()"); }
    public void Seek(double seconds) => Run(string.Create(CultureInfo.InvariantCulture, $"player&&player.seekTo({Math.Max(0, seconds):0.##},true)"));
    public void SetVolume(int volume) => Run($"player&&player.setVolume({Math.Clamp(volume, 0, 100)})");

    /// <summary>Dev tool: the current picture of the player (the WebView2 is not in WPF snapshots).</summary>
    public async Task CaptureAsync(Stream stream)
    {
        if (_web.CoreWebView2 == null) throw new InvalidOperationException("player not started");
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
    }

    private async void Run(string script)
    {
        if (_web.CoreWebView2 == null || !_pageReady) return;
        try { await _web.CoreWebView2.ExecuteScriptAsync(script); }
        catch (Exception ex) { Log.LogError(ex, "Player script failed"); }
    }

    private const string Page = """
        <!doctype html>
        <html><head><meta charset="utf-8"><meta name="referrer" content="strict-origin-when-cross-origin">
        <style>html,body{margin:0;height:100%;background:#000;overflow:hidden}#p{position:absolute;inset:0;width:100%;height:100%}</style></head>
        <body><div id="p"></div>
        <script>
        var player = null, ready = false, pending = null;
        function post(o) { window.chrome.webview.postMessage(JSON.stringify(o)); }
        function onYouTubeIframeAPIReady() {
          player = new YT.Player('p', {
            width: '100%', height: '100%',
            playerVars: { autoplay: 1, playsinline: 1, rel: 0, fs: 0, iv_load_policy: 3, disablekb: 1, origin: location.origin },
            events: {
              onReady: function () { ready = true; post({ t: 'ready' }); },
              onStateChange: function (e) { post({ t: 'state', s: e.data }); },
              onError: function (e) { post({ t: 'error', c: e.data }); }
            }
          });
        }
        function load(id, start, vol) { player.setVolume(vol); player.unMute(); player.loadVideoById({ videoId: id, startSeconds: start }); }
        setInterval(function () {
          if (ready && player && player.getCurrentTime) post({ t: 'time', p: player.getCurrentTime() || 0, d: player.getDuration() || 0 });
        }, 250);
        var s = document.createElement('script'); s.src = 'https://www.youtube.com/iframe_api';
        s.onerror = function () { post({ t: 'error', c: -1 }); };
        document.head.appendChild(s);
        </script></body></html>
        """;
}
