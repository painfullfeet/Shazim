using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Shazim.App.Services;
using Shazim.Core.Radio;

namespace Shazim.App.Views;

/// <summary>
/// The world map of the radios: MapLibre (bundled, App/Map) drawing OpenStreetMap's data in a WebView2, so it
/// zooms on the graphics card. This side only holds the places and marks and hears about the clicks. The map is
/// a native window: nothing of WPF shows above it, except pop-ups.
/// </summary>
public sealed class MapView : Border, IDisposable
{
    private const string Origin = "https://map.shazim.localhost/";
    private static readonly Core.Logging.ILogger<MapView> Log = new Core.Services.FileLogger<MapView>();
    private readonly WebView2 _web = new();
    private Task? _init;
    private bool _pageReady, _disposed;
    private IReadOnlyList<RadioPlace> _places = Array.Empty<RadioPlace>();
    private Dictionary<RadioPlace, int> _index = new();
    private IReadOnlyList<RadioPlace> _marked = Array.Empty<RadioPlace>();
    private RadioPlace? _current, _selected;
    private double[]? _view;
    private DateTime _themed;

    public event Action<RadioPlace>? PlaceClicked;
    public event Action? HomeClicked, RandomClicked;
    /// <summary>The map cannot be shown on this PC (no WebView2, no 3D graphics).</summary>
    public event Action? Failed;

    public MapView()
    {
        Child = _web;
        IsVisibleChanged += (_, _) => { if (IsVisible) { _ = _init ??= InitAsync(); SendTheme(); } };
        ThemeService.Changed += OnTheme;
        ThemeService.RainbowTicked += OnRainbow;
    }

    public void Dispose()
    {
        _disposed = true;
        ThemeService.Changed -= OnTheme;
        ThemeService.RainbowTicked -= OnRainbow;
        _web.Dispose();
    }

    /// <summary>The dots of the map. Clears the selection.</summary>
    public IReadOnlyList<RadioPlace> Places
    {
        get => _places;
        set
        {
            _places = value;
            _index = value.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);
            _selected = null;
            SendPlaces();
        }
    }

    /// <summary>The places of the favourite radios.</summary>
    public IReadOnlyList<RadioPlace> Marked { set { _marked = value; SendMarks(); } }

    /// <summary>The place of the radio that plays.</summary>
    public RadioPlace? Current { set { if (_current == value) return; _current = value; SendMarks(); } }

    /// <summary>The place whose radios are listed.</summary>
    public RadioPlace? Selected { set { if (_selected == value) return; _selected = value; SendMarks(); } }

    /// <summary>Shows a whole area (west, south, east, north).</summary>
    public void Show((double West, double South, double East, double North) b, bool fly)
    {
        _view = new[] { b.West, b.South, b.East, b.North };
        Send(new { t = "bounds", b = _view, fly });
    }

    /// <summary>Brings a place into sight, or flies to it when a zoom is given.</summary>
    public void Reveal(RadioPlace place, double zoom = 0)
    {
        if (_index.TryGetValue(place, out var i)) Send(new { t = "place", i, zoom });
    }

    private async Task InitAsync()
    {
        try
        {
            _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, ThemeService.Current.Ink.R, ThemeService.Current.Ink.G, ThemeService.Current.Ink.B);
            var env = await YouTubeHost.SharedEnvironmentAsync();
            await _web.EnsureCoreWebView2Async(env);
            if (_disposed) return;
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            // The page is inside Shazim.exe: nothing on the disk.
            core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) => Serve(env, e);
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; OpenCredit(e.Uri); } };
            core.NewWindowRequested += (_, e) => { e.Handled = true; OpenCredit(e.Uri); };
            core.ProcessFailed += (_, e) =>
            {
                Log.LogInformation("Map process failed: {Kind}", e.ProcessFailedKind);
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) { _pageReady = false; core.Reload(); }
            };
            core.WebMessageReceived += OnMessage;
            core.Navigate(Origin + "index.html");
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            Log.LogError(ex, "Map unavailable");
            Failed?.Invoke();
        }
    }

    private static void Serve(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        var type = Path.GetExtension(name) switch { ".html" => "text/html", ".css" => "text/css", _ => "text/javascript" };
        var file = typeof(MapView).Assembly.GetManifestResourceStream("Shazim.Map." + name);
        e.Response = file == null
            ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
            : env.CreateWebResourceResponse(file, 200, "OK", $"Content-Type: {type}; charset=utf-8\nCache-Control: no-store");
    }

    /// <summary>The links of the credits open in the user's browser.</summary>
    private static void OpenCredit(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
            u.Host is "openfreemap.org" or "www.openmaptiles.org" or "openmaptiles.org" or "www.openstreetmap.org") Shell.Open(url);
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            switch (doc.RootElement.GetProperty("t").GetString())
            {
                case "ready":
                    _pageReady = true;
                    if (_view != null) Send(new { t = "bounds", b = _view, fly = false });
                    SendTheme();
                    SendPlaces();
                    break;
                case "place" when doc.RootElement.GetProperty("i").GetInt32() is var i && i >= 0 && i < _places.Count: PlaceClicked?.Invoke(_places[i]); break;
                case "home": HomeClicked?.Invoke(); break;
                case "random": RandomClicked?.Invoke(); break;
                case "log": Log.LogInformation("Map: {Message}", doc.RootElement.GetProperty("m").GetString() ?? ""); break;
                case "failed":
                    Log.LogInformation("Map refused: {Message}", doc.RootElement.GetProperty("m").GetString() ?? "");
                    Failed?.Invoke();
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException) { }
    }

    private void SendPlaces()
    {
        if (!_pageReady) return;
        Send(new
        {
            t = "places",
            list = _places.Select(p => new object[] { Math.Round(p.Lon, 4), Math.Round(p.Lat, 4), p.Stations.Count, RadioView.PlaceName(p), p.CountryCode }),
            countries = _places.GroupBy(p => p.CountryCode).ToDictionary(g => g.Key, g => g.Key.Length == 2 ? RadioView.CountryName(g.Key, g.First().Country) : g.First().Country),
        });
        SendMarks();
    }

    private void SendMarks() => Send(new { t = "marks", fav = _marked.Select(At).Where(i => i >= 0), cur = At(_current), sel = At(_selected) });

    private int At(RadioPlace? p) => p != null && _index.TryGetValue(p, out var i) ? i : -1;

    private void OnTheme(object? sender, EventArgs e) => SendTheme();

    /// <summary>The multicolour mode changes the colour all the time: once a second is enough for the dots.</summary>
    private void OnRainbow() { if (DateTime.UtcNow - _themed > TimeSpan.FromSeconds(1)) SendTheme(); }

    private void SendTheme()
    {
        if (!_pageReady || !IsVisible) return;
        _themed = DateTime.UtcNow;
        var p = ThemeService.Current;
        var accent = (Color)Application.Current.Resources["SignalColor"];
        Send(new
        {
            t = "init",
            lang = Loc.Instance.Culture.TwoLetterISOLanguageName,
            light = p.IsLight,
            colors = new
            {
                ink = ThemeService.ToHex(p.Ink), night = ThemeService.ToHex(p.Night), dusk = ThemeService.ToHex(p.Dusk), line = ThemeService.ToHex(p.Line),
                paper = ThemeService.ToHex(p.Paper), mist = ThemeService.ToHex(p.Mist), wave = ThemeService.ToHex(p.Wave),
                accent = ThemeService.ToHex(accent), onAccent = ThemeService.ToHex(ThemeService.OnAccent(accent)),
            },
            texts = new Dictionary<string, string>
            {
                ["in"] = Loc.T("radio.zoom_in"), ["out"] = Loc.T("radio.zoom_out"), ["globe"] = Loc.T("radio.map_round"), ["home"] = Loc.T("radio.recenter"),
                ["random"] = Loc.T("radio.random"), ["name"] = Loc.T("radio.globe_name"), ["credit"] = Loc.T("radio.credit"),
                ["one"] = Loc.T("radio.globe_place_one"), ["many"] = Loc.T("radio.globe_place"), ["offline"] = Loc.T("radio.map_offline"), ["retry"] = Loc.T("radio.map_retry"),
            },
        });
    }

    private void Send(object message)
    {
        if (!_pageReady || _disposed) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { Log.LogError(ex, "Map message failed"); }
    }

    /// <summary>Dev tool: the picture of the map (a WebView2 is not in WPF snapshots), after running a script if given.</summary>
    internal async Task<string> DevAsync(string script, Stream? picture)
    {
        var result = script.Length > 0 ? await _web.CoreWebView2.ExecuteScriptAsync(script) : "";
        if (picture != null) await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, picture);
        return result;
    }
}
