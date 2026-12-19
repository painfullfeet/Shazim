using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Shazim.App.Services;
using Shazim.Core.Radio;

namespace Shazim.App.Infrastructure;

/// <summary>
/// The radio globe: the Earth drawn in 2D (orthographic projection) with a dot per place that has
/// radios. Drag to turn it, wheel or +/- to zoom, arrows to turn with the keyboard, click a dot
/// to pick its place. Colours follow the theme. Everything is drawn in <see cref="OnRender"/>:
/// a few tens of thousands of points, cheap enough to redraw at every mouse move.
/// </summary>
public sealed class GlobeCanvas : FrameworkElement
{
    private const double MinZoom = 0.9, MaxZoom = 60, ClickSlop = 4, PickRadius = 14;
    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private readonly GlobeMap _map = GlobeMap.World;
    private IReadOnlyList<RadioPlace> _places = Array.Empty<RadioPlace>();
    private (double A, double B, double Z)[] _placeVectors = Array.Empty<(double, double, double)>();
    private GlobeView _view = new(46, 2);
    private double _zoom = 1;
    private Point? _pressAt;
    private Point _lastMouse;
    private bool _dragged;
    private RadioPlace? _hover, _selected, _current;
    private RadioPlace[] _biggest = Array.Empty<RadioPlace>();
    private IReadOnlyList<RadioPlace> _marked = Array.Empty<RadioPlace>();
    private List<(string Name, double Lat, double Lon)> _countries = new();
    private (double Lat, double Lon, double Zoom) _flyFrom, _flyTo;
    private DateTime _flyStart;
    private bool _flying;
    // The globe itself (sea, land, dots) is kept as a drawing and only rebuilt when it moves,
    // zooms, resizes, gets new places or a new theme; hover, selection and the playing ring
    // are drawn over it, so moving the mouse costs almost nothing.
    private DrawingGroup? _base;
    private (double Lat, double Lon, double Zoom, double W, double H, bool Fast) _baseKey;

    public GlobeCanvas()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        // The theme event is static: listen only while shown, so a closed page can be collected.
        Loaded += (_, _) => { ThemeService.Changed -= OnThemeChanged; ThemeService.Changed += OnThemeChanged; Rebuild(); };
        Unloaded += (_, _) => { ThemeService.Changed -= OnThemeChanged; StopFlying(); };
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Rebuild);

    /// <summary>Forgets the cached globe (theme or places changed) and redraws.</summary>
    private void Rebuild()
    {
        _base = null;
        InvalidateVisual();
    }

    /// <summary>Raised when a place is clicked (or chosen with Enter on the hovered one).</summary>
    public event EventHandler<RadioPlace>? PlaceClicked;

    public double Zoom => _zoom;

    public IReadOnlyList<RadioPlace> Places
    {
        get => _places;
        set
        {
            _places = value;
            _placeVectors = value.Select(p => GlobeView.Vector(p.Lat, p.Lon)).ToArray();
            _biggest = value.OrderByDescending(p => p.Stations.Count).ToArray();
            _countries = value.Where(p => p.CountryCode.Length == 2).GroupBy(p => p.CountryCode)
                .OrderByDescending(g => g.Sum(p => p.Stations.Count))
                .Select(g => (Views.RadioView.CountryName(g.Key, g.First().Country), RadioPlace.CenterOf(g, g.Key)!.Value))
                .Select(x => (x.Item1, x.Value.Lat, x.Value.Lon)).ToList();
            _hover = _selected = _current = null;
            Rebuild();
        }
    }

    /// <summary>Places with a favourite station (drawn in the accent colour).</summary>
    public IReadOnlyList<RadioPlace> Marked { get => _marked; set { _marked = value; InvalidateVisual(); } }

    public RadioPlace? Selected { get => _selected; set { _selected = value; InvalidateVisual(); } }

    /// <summary>The place of the station playing (drawn with a ring).</summary>
    public RadioPlace? Current { get => _current; set { if (_current != value) { _current = value; InvalidateVisual(); } } }

    // ===== Moving =====

    /// <summary>Turns (and zooms) smoothly to a position.</summary>
    public void FlyTo(double lat, double lon, double? zoom = null)
    {
        var target = Math.Clamp(zoom ?? _zoom, MinZoom, MaxZoom);
        // Go the short way round.
        var toLon = _view.Lon + GlobeView.NormalizeLon(lon - _view.Lon);
        _flyFrom = (_view.Lat, _view.Lon, _zoom);
        _flyTo = (lat, toLon, target);
        _flyStart = DateTime.UtcNow;
        if (!_flying) { _flying = true; CompositionTarget.Rendering += OnFlyFrame; }
    }

    /// <summary>Jumps without animation (first display).</summary>
    public void JumpTo(double lat, double lon, double zoom)
    {
        StopFlying();
        _view = new GlobeView(lat, lon);
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        InvalidateVisual();
    }

    public void ZoomBy(double factor) => FlyTo(_view.Lat, _view.Lon, _zoom * factor);

    private void OnFlyFrame(object? sender, EventArgs e)
    {
        var t = Math.Min(1, (DateTime.UtcNow - _flyStart).TotalMilliseconds / 700);
        var k = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; // ease in-out
        _view = new GlobeView(_flyFrom.Lat + (_flyTo.Lat - _flyFrom.Lat) * k, _flyFrom.Lon + (_flyTo.Lon - _flyFrom.Lon) * k);
        // Zoom moves on a log scale so it feels even.
        _zoom = Math.Exp(Math.Log(_flyFrom.Zoom) + (Math.Log(_flyTo.Zoom) - Math.Log(_flyFrom.Zoom)) * k);
        InvalidateVisual();
        if (t >= 1) StopFlying();
    }

    private void StopFlying()
    {
        if (!_flying) return;
        _flying = false;
        CompositionTarget.Rendering -= OnFlyFrame;
        InvalidateVisual(); // final frame with the borders
    }

    private double Radius => Math.Max(10, Math.Min(ActualWidth, ActualHeight) / 2 * 0.9) * _zoom;
    private Point Center => new(ActualWidth / 2, ActualHeight / 2);

    private Point ToScreen(double x, double y) => new(Center.X + x * Radius, Center.Y - y * Radius);

    private (double Lat, double Lon)? PositionAt(Point p) =>
        _view.Unproject((p.X - Center.X) / Radius, (Center.Y - p.Y) / Radius);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        StopFlying();
        _pressAt = _lastMouse = e.GetPosition(this);
        _dragged = false;
        CaptureMouse();
        if (e.ClickCount == 2 && PositionAt(_lastMouse) is { } pos) { FlyTo(pos.Lat, pos.Lon, _zoom * 2.5); _pressAt = null; }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_pressAt is { } start && e.LeftButton == MouseButtonState.Pressed)
        {
            if (!_dragged && (p - start).Length > ClickSlop) { _dragged = true; Cursor = Cursors.SizeAll; }
            if (_dragged)
            {
                var degPerPixel = 180 / (Math.PI * Radius);
                _view = new GlobeView(_view.Lat + (p.Y - _lastMouse.Y) * degPerPixel, _view.Lon - (p.X - _lastMouse.X) * degPerPixel);
                InvalidateVisual();
            }
        }
        else SetHover(Pick(p));
        _lastMouse = p;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var wasClick = _pressAt != null && !_dragged;
        _pressAt = null;
        var wasDrag = _dragged;
        _dragged = false;
        Cursor = Cursors.Hand;
        ReleaseMouseCapture();
        if (wasDrag) InvalidateVisual(); // redraw with the borders
        if (wasClick && Pick(e.GetPosition(this)) is { } place) Choose(place);
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(null);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        StopFlying();
        var factor = Math.Pow(1.25, e.Delta / 120.0);
        var target = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        // Zooming in also moves towards the point under the mouse, so it stays roughly in place.
        if (target > _zoom && PositionAt(e.GetPosition(this)) is { } pos)
        {
            var k = 1 - _zoom / target;
            var lon = _view.Lon + GlobeView.NormalizeLon(pos.Lon - _view.Lon) * k;
            _view = new GlobeView(_view.Lat + (pos.Lat - _view.Lat) * k, lon);
        }
        _zoom = target;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = 8 / _zoom;
        switch (e.Key)
        {
            case Key.Left: FlyTo(_view.Lat, _view.Lon - step); break;
            case Key.Right: FlyTo(_view.Lat, _view.Lon + step); break;
            case Key.Up: FlyTo(_view.Lat + step, _view.Lon); break;
            case Key.Down: FlyTo(_view.Lat - step, _view.Lon); break;
            case Key.Add or Key.OemPlus: ZoomBy(1.6); break;
            case Key.Subtract or Key.OemMinus: ZoomBy(1 / 1.6); break;
            case Key.Enter or Key.Space:
                // Keyboard pick: the place nearest to the middle of the globe.
                if (Pick(Center, double.MaxValue) is { } place) Choose(place);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Choose(RadioPlace place)
    {
        Selected = place;
        PlaceClicked?.Invoke(this, place);
    }

    private void SetHover(RadioPlace? place)
    {
        if (place == _hover) return;
        _hover = place;
        InvalidateVisual();
    }

    /// <summary>The visible place nearest to a screen point, within <paramref name="maxDistance"/> pixels.</summary>
    private RadioPlace? Pick(Point p, double maxDistance = PickRadius)
    {
        RadioPlace? best = null;
        var bestD = maxDistance * maxDistance;
        for (int i = 0; i < _places.Count; i++)
        {
            var (a, b, z) = _placeVectors[i];
            if (!_view.Project(a, b, z, out var x, out var y)) continue;
            var s = ToScreen(x, y);
            var d = (s.X - p.X) * (s.X - p.X) + (s.Y - p.Y) * (s.Y - p.Y);
            // Bigger places win ties, so a click near a city does not land on a lone station beside it.
            d -= DotRadius(_places[i]) * 2;
            if (d < bestD) { bestD = d; best = _places[i]; }
        }
        return best;
    }

    private double DotRadius(RadioPlace p) =>
        Math.Min(7, 1.8 + 0.9 * Math.Log2(p.Stations.Count)) * Math.Clamp(0.5 * Math.Sqrt(_zoom), _places.Count > 1500 ? 0.5 : 1, 1.8); // small from afar when there are many, or Europe is one blob

    // ===== Drawing =====

    private static Brush Res(string key, Brush fallback) => Application.Current?.TryFindResource(key) as Brush ?? fallback;

    private static Color ColorOf(Brush b) => b is SolidColorBrush s ? s.Color : Colors.Gray;

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the whole area takes the mouse
        if (ActualWidth < 20 || ActualHeight < 20) return;

        // While dragging or flying, borders are left out: they are the costliest part to draw.
        var fast = _dragged || _flying;
        var key = (_view.Lat, _view.Lon, _zoom, ActualWidth, ActualHeight, fast);
        if (_base == null || key != _baseKey)
        {
            _base = BuildBase(fast);
            _baseKey = key;
        }
        dc.DrawDrawing(_base);

        var paper = ColorOf(Res("PaperBrush", Brushes.White));
        var night = ColorOf(Res("NightBrush", Brushes.Black));
        var paperBrush = new SolidColorBrush(paper);
        paperBrush.Freeze();
        foreach (var m in _marked)
            if (ScreenOf(m, out var at)) dc.DrawEllipse(Res("SignalBrush", Brushes.HotPink), new Pen(paperBrush, 1.5), at, Math.Max(5, DotRadius(m)), Math.Max(5, DotRadius(m)));
        DrawRing(dc, _selected, new Pen(paperBrush, 2), 5);
        DrawRing(dc, _current, new Pen(Res("SignalBrush", Brushes.HotPink), 2.5), 8);
        if (_hover != null) DrawLabel(dc, _hover, paperBrush, night);
    }

    private DrawingGroup BuildBase(bool fast)
    {
        var paper = ColorOf(Res("PaperBrush", Brushes.White));
        var line = ColorOf(Res("LineBrush", Brushes.DimGray));
        var dusk = ColorOf(Res("DuskBrush", Brushes.DimGray));
        var night = ColorOf(Res("NightBrush", Brushes.Black));
        var wave = Res("WaveBrush", Brushes.DeepSkyBlue);
        var c = Center;
        var r = Radius;
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            // Sea: a soft radial gradient, lit from the top left.
            var sea = new RadialGradientBrush(Lerp(dusk, paper, 0.06), night) { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.45, 0.4), RadiusX = 0.75, RadiusY = 0.75 };
            sea.Freeze();
            var rim = new Pen(new SolidColorBrush(Color.FromArgb(70, line.R, line.G, line.B)), 1);
            rim.Freeze();
            dc.DrawEllipse(sea, rim, c, r, r);

            // Land: every country filled, borders drawn in the sea colour.
            var land = new SolidColorBrush(Lerp(line, paper, 0.12));
            land.Freeze();
            Pen? border = null;
            if (!fast)
            {
                border = new Pen(new SolidColorBrush(Color.FromArgb(150, night.R, night.G, night.B)), Math.Clamp(0.35 * Math.Sqrt(_zoom), 0.35, 1.2));
                border.Freeze();
            }
            dc.PushClip(new EllipseGeometry(c, r, r));
            dc.DrawGeometry(land, border, BuildLand(c, r));

            // Places: one geometry; Nonzero so overlapping dots stay solid.
            var dots = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var g = dots.Open())
            {
                for (int i = 0; i < _places.Count; i++)
                {
                    var (a, b, z) = _placeVectors[i];
                    if (!_view.Project(a, b, z, out var x, out var y)) continue;
                    var p = new Point(c.X + x * r, c.Y - y * r);
                    if (p.X < -10 || p.Y < -10 || p.X > ActualWidth + 10 || p.Y > ActualHeight + 10) continue;
                    AddDot(g, p, DotRadius(_places[i]));
                }
            }
            dots.Freeze();
            // A thin dark edge keeps neighbours apart.
            var edge = fast ? null : new Pen(new SolidColorBrush(Color.FromArgb(170, night.R, night.G, night.B)), 0.8);
            edge?.Freeze();
            dc.DrawGeometry(wave, edge, dots);
            dc.Pop();
            if (!fast) DrawNames(dc, paper, night);
        }
        group.Freeze();
        return group;
    }

    /// <summary>Names to find one's way: countries from afar, the biggest places from close. Never one over another.</summary>
    private void DrawNames(DrawingContext dc, Color text, Color halo)
    {
        const int max = 24;
        var fill = new SolidColorBrush(text);
        fill.Freeze();
        var outline = new Pen(new SolidColorBrush(Color.FromArgb(220, halo.R, halo.G, halo.B)), 3.5) { LineJoin = PenLineJoin.Round };
        outline.Freeze();
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var taken = new List<Rect>();
        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var close = _zoom >= 7;
        var names = close ? _biggest.Select(p => (Name: Views.RadioView.PlaceName(p), p.Lat, p.Lon, Up: DotRadius(p) + 3)) : _countries.Select(c => (c.Name, c.Lat, c.Lon, Up: 0.0));
        foreach (var n in names)
        {
            if (taken.Count >= max) break;
            if (said.Contains(n.Name) || !_view.Project(n.Lat, n.Lon, out var x, out var y) || x * x + y * y > 0.85) continue;
            var p = ToScreen(x, y);
            if (p.X < 0 || p.Y < 0 || p.X > ActualWidth || p.Y > ActualHeight) continue;
            var ft = new FormattedText(n.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, close ? 12 : 13, fill, dpi);
            var box = new Rect(p.X - ft.Width / 2, n.Up > 0 ? p.Y - n.Up - ft.Height : p.Y - ft.Height / 2, ft.Width, ft.Height);
            var room = Rect.Inflate(box, 8, 4);
            if (taken.Any(t => t.IntersectsWith(room))) continue;
            taken.Add(room);
            said.Add(n.Name);
            var shape = ft.BuildGeometry(box.TopLeft);
            dc.DrawGeometry(null, outline, shape);
            dc.DrawGeometry(fill, null, shape);
        }
    }

    /// <summary>
    /// Projects the country outlines. Points on the far side are pushed onto the edge of the disc,
    /// so countries that cross the edge close along it; rings entirely on the far side are skipped,
    /// and points closer than about a pixel to the previous one are dropped (zoomed out, most are).
    /// </summary>
    private StreamGeometry BuildLand(Point c, double r)
    {
        var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
        var minStep2 = 0.8 * 0.8 / (r * r);
        using (var g = geo.Open())
        {
            var pts = new List<Point>(512);
            foreach (var ring in _map.Rings)
            {
                pts.Clear();
                bool anyFront = false;
                double lastX = double.NaN, lastY = double.NaN;
                for (int k = 0; k < ring.Length; k += 3)
                {
                    var front = _view.Project(ring[k], ring[k + 1], ring[k + 2], out var x, out var y);
                    if (front) anyFront = true;
                    else
                    {
                        var len = Math.Sqrt(x * x + y * y);
                        if (len > 1e-9) { x /= len; y /= len; }
                    }
                    if (pts.Count > 0 && (x - lastX) * (x - lastX) + (y - lastY) * (y - lastY) < minStep2) continue;
                    lastX = x; lastY = y;
                    pts.Add(new Point(c.X + x * r, c.Y - y * r));
                }
                if (!anyFront || pts.Count < 3) continue;
                g.BeginFigure(pts[0], isFilled: true, isClosed: true);
                g.PolyLineTo(pts, isStroked: true, isSmoothJoin: false); // the first point again: a zero-length segment
            }
        }
        geo.Freeze();
        return geo;
    }

    /// <summary>A small octagon: looks round at these sizes and is much cheaper than arcs.</summary>
    private static void AddDot(StreamGeometryContext g, Point p, double radius)
    {
        const double k = 0.7071;
        g.BeginFigure(new Point(p.X + radius, p.Y), true, true);
        g.PolyLineTo(new[]
        {
            new Point(p.X + radius * k, p.Y + radius * k), new Point(p.X, p.Y + radius),
            new Point(p.X - radius * k, p.Y + radius * k), new Point(p.X - radius, p.Y),
            new Point(p.X - radius * k, p.Y - radius * k), new Point(p.X, p.Y - radius),
            new Point(p.X + radius * k, p.Y - radius * k),
        }, true, false);
    }

    public bool ScreenOf(RadioPlace place, out Point p)
    {
        p = default;
        if (!_view.Project(place.Lat, place.Lon, out var x, out var y)) return false;
        p = ToScreen(x, y);
        return true;
    }

    private void DrawRing(DrawingContext dc, RadioPlace? place, Pen pen, double extra)
    {
        if (place == null || !ScreenOf(place, out var p)) return;
        var radius = DotRadius(place) + extra;
        dc.DrawEllipse(null, pen, p, radius, radius);
    }

    private void DrawLabel(DrawingContext dc, RadioPlace place, Brush text, Color back)
    {
        if (!ScreenOf(place, out var p)) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var label = $"{Views.RadioView.PlaceName(place)} · {place.Stations.Count.ToString("N0", Loc.Instance.Culture)}";
        var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, 12.5, text, dpi);
        var box = new Rect(p.X + 10, p.Y - ft.Height - 12, ft.Width + 16, ft.Height + 8);
        if (box.Right > ActualWidth - 4) box.X = p.X - 10 - box.Width;
        if (box.Top < 4) box.Y = p.Y + 10;
        var bg = new SolidColorBrush(Color.FromArgb(235, back.R, back.G, back.B));
        bg.Freeze();
        dc.DrawRoundedRectangle(bg, null, box, 7, 7);
        dc.DrawText(ft, new Point(box.X + 8, box.Y + 4));
        var dot = DotRadius(place) + 3;
        dc.DrawEllipse(null, new Pen(text, 1.5), p, dot, dot);
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
