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

            var env = await SharedEnvironmentAsync();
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
                // Deezer's sign-in opens in a Shazim window that shares this player's cookies.
                if (IsDeezer(e.Uri))
                {
                    e.Handled = true;
                    DeezerLoginWindow.Open(e.Uri);
                    return;
                }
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

    private static Task<CoreWebView2Environment>? _environment;

    /// <summary>One browser profile for the player and the Deezer sign-in window (same cookies).</summary>
    public static Task<CoreWebView2Environment> SharedEnvironmentAsync() => _environment ??= CoreWebView2Environment.CreateAsync(null,
        Path.Combine(Core.AppPaths.DataDirectory, "webview"), new CoreWebView2EnvironmentOptions(
            // The media keys and the Windows media flyout belong to Shazim's own player (MediaControlsService),
            // not to a second Chromium media session.
            "--autoplay-policy=no-user-gesture-required --disable-features=HardwareMediaKeyHandling,MediaSessionService"));

    internal static bool IsDeezer(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        (u.Host.Equals("deezer.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".deezer.com", StringComparison.OrdinalIgnoreCase));

    private long? _pendingDeezer;

    public void LoadDeezer(long trackId)
    {
        _ = EnsureReadyAsync();
        if (!_pageReady) { _pendingDeezer = trackId; return; }
        Run(string.Create(CultureInfo.InvariantCulture, $"deezer({trackId})"));
    }

    public void StopDeezer() { _pendingDeezer = null; Run("stopDeezer()"); }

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
                    if (_pendingDeezer is { } dz) { _pendingDeezer = null; LoadDeezer(dz); }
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
        try { await EnsureReadyAsync(); }
        catch (Exception ex)
        {
            // WebView2 could not start: same path as a missing runtime (the player falls back to audio or a preview).
            Log.LogError(ex, "Video player could not start");
            Failed?.Invoke(-1);
            return;
        }
        if (!IsAvailable) return;
        if (!_pageReady) { _pending = (videoId, startSeconds, volume); return; }
        Run(string.Create(CultureInfo.InvariantCulture, $"load('{videoId}',{Math.Max(0, startSeconds):0.##},{Math.Clamp(volume, 0, 100)})"));
    }

    /// <summary>
    /// Starts <paramref name="videoId"/> in the second player and crossfades to it over
    /// <paramref name="seconds"/> (a very short fade = gapless).
    /// </summary>
    public void Fade(string videoId, double seconds, int volume)
    {
        if (!YouTubeVideoService.IsVideoId(videoId)) { Failed?.Invoke(2); return; }
        if (!_pageReady) { Load(videoId, 0, volume); return; }
        Run(string.Create(CultureInfo.InvariantCulture, $"fade('{videoId}',{Math.Clamp(seconds, 0.1, 15):0.##},{Math.Clamp(volume, 0, 100)})"));
    }

    public void Play() => Run("play()");
    public void Pause() => Run("pause()");
    public void Stop() { _pending = null; Run("stopAll()"); }
    public void Seek(double seconds) => Run(string.Create(CultureInfo.InvariantCulture, $"seek({Math.Max(0, seconds):0.##})"));
    public void SetVolume(int volume) => Run($"vol({Math.Clamp(volume, 0, 100)})");
    /// <summary>Playback speed, 0.5..2 (YouTube's own control).</summary>
    public void SetRate(double rate) => Run(string.Create(CultureInfo.InvariantCulture, $"rate({Math.Clamp(rate, 0.5, 2):0.##})"));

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
        <style>html,body{margin:0;height:100%;background:#000;overflow:hidden}
        .w{position:absolute;inset:0;transition:opacity .7s ease}.w>*{width:100%;height:100%}</style></head>
        <body><div class="w" id="w0"><div id="p0"></div></div><div class="w" id="w1" style="opacity:0"><div id="p1"></div></div><div class="w" id="w2" style="opacity:0;background:#121216"><iframe id="dz" src="about:blank" frameborder="0" allow="encrypted-media; autoplay; clipboard-write"></iframe></div>
        <script>
        // Two players: the active one plays, the other takes over during a crossfade.
        var P = [null, null], ok = [false, false], active = 0, timer = null, target = 50, speed = 1;
        function post(o) { window.chrome.webview.postMessage(JSON.stringify(o)); }
        function make(i) {
          P[i] = new YT.Player('p' + i, {
            width: '100%', height: '100%',
            playerVars: { autoplay: 1, playsinline: 1, rel: 0, fs: 0, iv_load_policy: 3, disablekb: 1, origin: location.origin },
            events: {
              onReady: function () { ok[i] = true; if (ok[0] && ok[1]) post({ t: 'ready' }); },
              onStateChange: function (e) {
                if (e.data === 1 && speed !== 1) P[i].setPlaybackRate(speed);
                if (i === active) post({ t: 'state', s: e.data });
              },
              onError: function (e) { if (i === active) post({ t: 'error', c: e.data }); }
            }
          });
        }
        function onYouTubeIframeAPIReady() { make(0); make(1); }
        function show(i) {
          for (var k = 0; k < 3; k++) {
            var st = document.getElementById('w' + k).style, on = k === i;
            st.opacity = on ? 1 : 0; st.pointerEvents = on ? 'auto' : 'none'; st.zIndex = on ? 2 : 1;
          }
        }
        // Deezer's own widget (full songs when the user is signed in to Deezer, 30 s otherwise).
        function deezer(id) {
          stopAll();
          document.getElementById('dz').src = 'https://widget.deezer.com/widget/dark/track/' + id + '?autoplay=true&tracklist=false';
          show(2);
        }
        function stopDeezer() { var f = document.getElementById('dz'); if (f.getAttribute('src') !== 'about:blank') f.src = 'about:blank'; }
        function endFade() { if (timer) { clearInterval(timer); timer = null; P[1 - active].stopVideo(); } }
        function load(id, start, v) {
          endFade(); target = v; P[1 - active].stopVideo();
          P[active].setVolume(v); P[active].unMute(); P[active].loadVideoById({ videoId: id, startSeconds: start }); show(active);
        }
        function fade(id, secs, v) {
          endFade(); target = v;
          var from = active, to = 1 - active; active = to;
          P[to].setVolume(0); P[to].unMute(); P[to].loadVideoById({ videoId: id, startSeconds: 0 }); show(to);
          var t0 = Date.now(), ms = secs * 1000;
          timer = setInterval(function () {
            var k = Math.min(1, (Date.now() - t0) / ms);
            P[to].setVolume(Math.round(target * k)); P[from].setVolume(Math.round(target * (1 - k)));
            if (k >= 1) endFade();
          }, 50);
        }
        function play() { P[active].playVideo(); }
        function pause() { endFade(); P[active].pauseVideo(); }
        function stopAll() { endFade(); if (P[0]) P[0].stopVideo(); if (P[1]) P[1].stopVideo(); }
        function seek(s) { P[active].seekTo(s, true); }
        function vol(v) { target = v; if (!timer) P[active].setVolume(v); }
        function rate(r) { speed = r; P[0].setPlaybackRate(r); P[1].setPlaybackRate(r); }
        setInterval(function () {
          var p = P[active];
          if (ok[active] && p && p.getCurrentTime) post({ t: 'time', p: p.getCurrentTime() || 0, d: p.getDuration() || 0 });
        }, 250);
        var s = document.createElement('script'); s.src = 'https://www.youtube.com/iframe_api';
        s.onerror = function () { post({ t: 'error', c: -1 }); };
        document.head.appendChild(s);
        </script></body></html>
        """;
}
