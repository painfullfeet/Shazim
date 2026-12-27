using System.Text.Json;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using Shazim.Core.Logging;
using Shazim.Core.Services;

namespace Kelzik;

/// <summary>The screen: the page of www/ in a WebView, and what only a screen can do (permissions, file picker, links).</summary>
[Activity(MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout |
                           ConfigChanges.KeyboardHidden | ConfigChanges.Keyboard | ConfigChanges.UiMode | ConfigChanges.Density)]
public sealed class MainActivity : Activity
{
    // A reserved name (.localhost): never a real site, but a proper https origin for YouTube's player.
    private const string Host = "kelzik.localhost", Home = "https://" + Host + "/";
    private const int AskMicrophone = 1, AskNotifications = 2, Pick = 3, AskMusic = 4;
    /// <summary>What a widget asks for: one of <see cref="Places"/>.</summary>
    public const string Go = "go";
    private static readonly string[] Places = { "listen", "radio", "podcasts" };
    private static readonly ILogger<MainActivity> Log = new FileLogger<MainActivity>();
    private WebView? _web;
    private WebMessagePort? _port;
    private TaskCompletionSource<bool>? _microphone, _music;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        App.Current.Phone.Screen = this;
        var root = new FrameLayout(this);
        root.SetBackgroundColor(Color.ParseColor("#17142b"));
        root.SetOnApplyWindowInsetsListener(new Insets());
        _web = new WebView(this);
        _web.SetBackgroundColor(Color.ParseColor("#17142b"));
        var s = _web.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;                  // YouTube's player
        s.MediaPlaybackRequiresUserGesture = false;  // the tap was on the page, not in YouTube's frame
        s.AllowFileAccess = s.AllowContentAccess = false;
        s.TextZoom = 100;
        _web.SetWebViewClient(new Pages(this));
        root.AddView(_web, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        SetContentView(root);
        App.Current.Api.Event += OnEvent;
        // Not again when Android rebuilds the screen, nor when the app comes back from the recent ones.
        if (state == null && Intent?.Flags.HasFlag(ActivityFlags.LaunchedFromHistory) != true) App.Current.Api.Go = PlaceIn(Intent);
        _web.LoadUrl(Home);
    }

    private static string PlaceIn(Intent? intent) => intent?.GetStringExtra(Go) is { } go && Places.Contains(go) ? go : "";

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (PlaceIn(intent) is not { Length: > 0 } go) return;
        if (_port != null) Send(new { ev = "go", d = go }); else App.Current.Api.Go = go;
    }

    protected override void OnDestroy()
    {
        App.Current.Api.Event -= OnEvent;
        if (App.Current.Phone.Screen == this) App.Current.Phone.Screen = null;
        _port?.Close();
        _port = null;
        _web?.Destroy();
        _web = null;
        base.OnDestroy();
    }

    // The video stops with the screen, as YouTube asks; podcasts and radios are not played by the page.
    protected override void OnStop() { base.OnStop(); Send(new { ev = "paused" }); _web?.OnPause(); }
    protected override void OnStart()
    {
        base.OnStart();
        _web?.OnResume();
        if (_port != null) _ = AnswerAsync("""{"id":0,"m":"player.state","a":{}}""", asEvent: "player");
    }

#pragma warning disable CS0672, CA1422 // the older way still works everywhere: see enableOnBackInvokedCallback in the manifest
    public override void OnBackPressed() { if (_port != null) Send(new { ev = "back" }); else MoveTaskToBack(true); }
#pragma warning restore CS0672, CA1422

    // ===== The page and the app =====

    /// <summary>A private line to the page itself. Unlike addJavascriptInterface, YouTube's frame inside it cannot use it.</summary>
    private void Connect()
    {
        _port?.Close();
        var ports = _web!.CreateWebMessageChannel()!;
        _port = ports[0];
        _port.SetWebMessageCallback(new Calls(this));
        _web.PostWebMessage(new WebMessage("kelzik", new[] { ports[1] }), Android.Net.Uri.Parse("https://" + Host)!);
    }

    private void OnEvent(string name, object? data) => RunOnUiThread(() => Send(new { ev = name, d = data }));

    private void Send(object message)
    {
        try { _port?.PostMessage(new WebMessage(JsonSerializer.Serialize(message, Api.Json))); }
        catch (Java.Lang.IllegalStateException) { } // the page is gone
    }

    private async Task AnswerAsync(string text, string? asEvent = null)
    {
        int id = 0;
        try
        {
            using var call = JsonDocument.Parse(text);
            id = call.RootElement.GetProperty("id").GetInt32();
            var answer = await App.Current.Api.CallAsync(call.RootElement.GetProperty("m").GetString()!, call.RootElement.GetProperty("a"));
            if (asEvent != null) Send(new { ev = asEvent, d = answer }); else Send(new { id, r = answer });
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Call failed");
            Send(new { id, e = App.Current.Api.Explain(ex) });
        }
        if (App.Current.Api.Player.IsPlaying) AskForNotifications();
    }

    private sealed class Calls(MainActivity screen) : WebMessagePort.WebMessageCallback
    {
        public override void OnMessage(WebMessagePort? port, WebMessage? message) { if (message?.Data is { } text) _ = screen.AnswerAsync(text); }
    }

    private sealed class Pages(MainActivity screen) : WebViewClient
    {
        /// <summary>The page's own files come from the app; the rest (pictures, YouTube) from the network.</summary>
        public override WebResourceResponse? ShouldInterceptRequest(WebView? view, IWebResourceRequest? request)
        {
            if (request?.Url is not { } url || url.Host != Host) return null;
            var path = (url.Path ?? "/").TrimStart('/');
            var file = Api.Open(path);
            return file != null ? new WebResourceResponse(Api.TypeOf(path), "utf-8", file)
                : new WebResourceResponse("text/plain", "utf-8", 404, "Not Found", null, new MemoryStream());
        }

        public override void OnPageFinished(WebView? view, string? url) { if (url == Home) screen.Connect(); }

        /// <summary>The page never goes elsewhere: a link inside YouTube's player opens in the browser or in YouTube.</summary>
        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request)
        {
            if (request?.Url is not { } url || !request.IsForMainFrame || url.Host == Host) return false;
            if (Shazim.Core.Security.LinkPolicy.Sanitize(url.ToString()) is { } safe) screen.OpenLink(safe);
            return true;
        }

        /// <summary>Android may take the page's memory back: a new one, instead of the app closing.</summary>
        public override bool OnRenderProcessGone(WebView? view, RenderProcessGoneDetail? detail) { screen.Recreate(); return true; }
    }

    /// <summary>Android draws the app under its bars and its keyboard: the page gets what is left.</summary>
    private sealed class Insets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
                v.SetPadding(i.Left, i.Top, i.Right, i.Bottom);
                return WindowInsets.Consumed!;
            }
            v.SetPadding(insets.SystemWindowInsetLeft, insets.SystemWindowInsetTop, insets.SystemWindowInsetRight, insets.SystemWindowInsetBottom);
            return insets.ConsumeSystemWindowInsets()!;
        }
    }

    // ===== What only the screen can do =====

    public Task<bool> AskMicrophoneAsync()
    {
        if (CheckSelfPermission(Manifest.Permission.RecordAudio) == Permission.Granted) return Task.FromResult(true);
        _microphone?.TrySetResult(false);
        _microphone = new TaskCompletionSource<bool>();
        RequestPermissions(new[] { Manifest.Permission.RecordAudio }, AskMicrophone);
        return _microphone.Task;
    }

    public Task<bool> AskMusicAsync()
    {
        var needed = Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu ? Manifest.Permission.ReadMediaAudio : Manifest.Permission.ReadExternalStorage;
        if (CheckSelfPermission(needed) == Permission.Granted) return Task.FromResult(true);
        _music?.TrySetResult(false);
        _music = new TaskCompletionSource<bool>();
        RequestPermissions(new[] { needed }, AskMusic);
        return _music.Task;
    }

    /// <summary>Karaoke: without the phone's bars, until a swipe from the edge.</summary>
    public void FullScreen(bool on)
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            if (Window?.InsetsController is not { } bars) return;
            bars.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
            if (on) bars.Hide(WindowInsets.Type.SystemBars()); else bars.Show(WindowInsets.Type.SystemBars());
        }
        else Window!.DecorView.SystemUiVisibility = (StatusBarVisibility)(on ? SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation | SystemUiFlags.ImmersiveSticky : SystemUiFlags.Visible);
    }

    private bool _askedNotifications;

    /// <summary>Asked when something plays, not at the first start: the controls on the lock screen need it.</summary>
    private void AskForNotifications()
    {
        if (_askedNotifications || Build.VERSION.SdkInt < BuildVersionCodes.Tiramisu) return;
        _askedNotifications = true;
        if (CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
            RequestPermissions(new[] { Manifest.Permission.PostNotifications }, AskNotifications);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == AskMusic) _music?.TrySetResult(grantResults.Length > 0 && grantResults[0] == Permission.Granted);
        if (requestCode == AskMicrophone) _microphone?.TrySetResult(grantResults.Length > 0 && grantResults[0] == Permission.Granted);
    }

    public void OpenLink(string url)
    {
        try { StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(url))); }
        catch (ActivityNotFoundException) { } // no app for it
    }

    public void Share(string text) =>
        StartActivity(Intent.CreateChooser(new Intent(Intent.ActionSend).SetType("text/plain")!.PutExtra(Intent.ExtraText, text), (string?)null));

    public void KeepScreenOn(bool on)
    {
        if (on) Window!.AddFlags(WindowManagerFlags.KeepScreenOn); else Window!.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    public void PickFile()
    {
        var intent = new Intent(Intent.ActionOpenDocument).AddCategory(Intent.CategoryOpenable)!.SetType("*/*")!; // .opml has no type of its own
        try { StartActivityForResult(intent, Pick); } catch (ActivityNotFoundException) { }
    }

    protected override async void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != Pick || resultCode != Result.Ok || data?.Data is not { } uri) return;
        var api = App.Current.Api;
        var copy = System.IO.Path.Combine(CacheDir!.AbsolutePath, "import");
        try
        {
            var told = await Task.Run(async () =>
            {
                await using (var from = ContentResolver!.OpenInputStream(uri) ?? throw new IOException())
                await using (var to = File.Create(copy))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    for (int n; (n = await from.ReadAsync(buffer)) > 0; await to.WriteAsync(buffer.AsMemory(0, n)))
                        if ((total += n) > 100_000_000) throw new InvalidDataException("too big");
                }
                return await api.ImportAsync(copy);
            });
            api.Raise("imported", told);
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Import failed");
            api.Raise("imported", api.TextOf("phone.import_bad"));
        }
        finally { try { File.Delete(copy); } catch (IOException) { } }
    }
}
