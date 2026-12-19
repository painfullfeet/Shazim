using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Shazim.App.Infrastructure;
using Shazim.Core.Services;

namespace Shazim.App.Views;

/// <summary>"Your year in Shazim": big numbers, top songs and artists, a few fun facts; copyable to share.</summary>
public sealed class YearRecapWindow : Window
{
    private readonly Func<int, Task<YearRecap>> _compute;
    private readonly StackPanel _body = new();
    private readonly TextBlock _yearText = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private YearRecap? _recap;
    private int _year;

    public YearRecapWindow(Window? owner, int year, Func<int, Task<YearRecap>> compute)
    {
        _compute = compute;
        _year = year;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Title = Loc.T("recap.button");

        // Header: accent gradient, year with arrows.
        var title = new TextBlock { Text = Loc.T("recap.title"), FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        _yearText.Foreground = Brushes.White;
        var prev = Arrow("‹", -1, "recap.previous");
        var next = Arrow("›", 1, "recap.next");
        var years = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { prev, _yearText, next } };
        var header = new Border { CornerRadius = new CornerRadius(18, 18, 0, 0), Padding = new Thickness(26, 22, 26, 18), Child = new StackPanel { Children = { title, years } } };
        header.SetResourceReference(Border.BackgroundProperty, "SignalBrush");
        header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

        var copy = new Button { Content = Loc.T("recap.copy"), Padding = new Thickness(18, 9, 18, 9), Margin = new Thickness(0, 0, 8, 0) };
        copy.SetResourceReference(StyleProperty, "SecondaryButton");
        copy.Click += (_, _) => Copy(copy);
        var close = new Button { Content = Loc.T("recap.close"), IsCancel = true, IsDefault = true, Padding = new Thickness(18, 9, 18, 9) };
        close.SetResourceReference(StyleProperty, "PrimaryButton");
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0), Children = { copy, close } };

        var scroll = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var inner = new DockPanel { Margin = new Thickness(26, 18, 26, 22) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        inner.Children.Add(buttons);
        inner.Children.Add(scroll);

        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(inner);
        var frame = new Border { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Child = layout, Margin = new Thickness(16) };
        frame.SetResourceReference(Border.BackgroundProperty, "NightBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        frame.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5 };
        Content = frame;
        Loaded += async (_, _) => await ShowYearAsync();
    }

    private Button Arrow(string glyph, int delta, string tip)
    {
        var b = new Button { Content = glyph, FontSize = 18, Padding = new Thickness(10, 0, 10, 2), Foreground = Brushes.White, ToolTip = Loc.T(tip) };
        b.SetResourceReference(StyleProperty, "GhostButton");
        System.Windows.Automation.AutomationProperties.SetName(b, Loc.T(tip));
        b.Click += async (_, _) => { _year += delta; await ShowYearAsync(); };
        return b;
    }

    private async Task ShowYearAsync()
    {
        _yearText.Text = _year.ToString(CultureInfo.InvariantCulture);
        _body.Children.Clear();
        _body.Children.Add(Muted(Loc.T("recap.loading")));
        _recap = await _compute(_year);
        _body.Children.Clear();
        var r = _recap;
        if (r.IsEmpty) { _body.Children.Add(Muted(Loc.F("recap.empty", _year))); return; }

        var tiles = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 16) };
        tiles.Children.Add(Tile(r.ShazamCount.ToString("N0", Loc.Instance.Culture), Loc.T("recap.shazams")));
        tiles.Children.Add(Tile(r.SongCount.ToString("N0", Loc.Instance.Culture), Loc.T("recap.songs")));
        tiles.Children.Add(Tile(r.ArtistCount.ToString("N0", Loc.Instance.Culture), Loc.T("recap.artists")));
        tiles.Children.Add(Tile(r.ListenMinutes.ToString("N0", Loc.Instance.Culture), Loc.T("recap.minutes")));
        _body.Children.Add(tiles);

        if (r.TopTracks.Count > 0)
        {
            _body.Children.Add(Section(Loc.T("recap.top_songs")));
            int i = 1;
            foreach (var t in r.TopTracks) _body.Children.Add(Line($"{i++}.  {t.Track.DisplayTitle}", t.Track.DisplayArtist, Loc.F("fmt.shazimed_times", Formats.Times(t.Count))));
        }
        if (r.TopArtists.Count > 0)
        {
            _body.Children.Add(Section(Loc.T("recap.top_artists")));
            int i = 1;
            foreach (var a in r.TopArtists) _body.Children.Add(Line($"{i++}.  {a.Name}", null, Formats.Times(a.Count)));
        }

        _body.Children.Add(Section(Loc.T("recap.facts")));
        foreach (var fact in Facts(r)) _body.Children.Add(Line(fact, null, null));
    }

    private static IEnumerable<string> Facts(YearRecap r)
    {
        if (r.BusiestMonth > 0) yield return Loc.F("recap.fact_month", Loc.Instance.Culture.DateTimeFormat.GetMonthName(r.BusiestMonth));
        if (r.FavoriteHour >= 0) yield return Loc.F("recap.fact_hour", $"{r.FavoriteHour:00}:00");
        if (!string.IsNullOrEmpty(r.TopGenre)) yield return Loc.F("recap.fact_genre", r.TopGenre);
        if (!string.IsNullOrEmpty(r.TopApp)) yield return Loc.F("recap.fact_app", r.TopApp);
        if (r.FirstOfYear is { Track: { } first } d)
            yield return Loc.F("recap.fact_first", first.DisplayTitle, first.DisplayArtist, d.DetectedAt.ToLocalTime().ToString("d MMMM", Loc.Instance.Culture));
    }

    /// <summary>The recap as text, for a message or a post.</summary>
    private void Copy(Button button)
    {
        if (_recap is not { IsEmpty: false } r) return;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Loc.F("recap.share_title", r.Year));
        sb.AppendLine(Loc.F("recap.share_numbers", r.ShazamCount, r.SongCount, r.ArtistCount, r.ListenMinutes));
        if (r.TopTracks.Count > 0) sb.AppendLine(Loc.T("recap.top_songs") + " : " + string.Join(", ", r.TopTracks.Take(3).Select(t => $"{t.Track.DisplayTitle} ({t.Track.DisplayArtist})")));
        if (r.TopArtists.Count > 0) sb.AppendLine(Loc.T("recap.top_artists") + " : " + string.Join(", ", r.TopArtists.Take(3).Select(a => a.Name)));
        sb.Append("https://github.com/painfullfeet/Shazim");
        try
        {
            Clipboard.SetText(sb.ToString());
            PlaylistMenu.Flash(button, Loc.T("recap.copied"));
        }
        catch (System.Runtime.InteropServices.COMException) { /* clipboard busy: nothing copied */ }
    }

    private static FrameworkElement Tile(string value, string label)
    {
        var v = new TextBlock { Text = value, FontSize = 26, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center };
        v.SetResourceReference(TextBlock.ForegroundProperty, "PaperBrush");
        v.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        var l = Muted(label);
        l.TextAlignment = TextAlignment.Center;
        l.FontSize = 12;
        return new StackPanel { Margin = new Thickness(4), Children = { v, l } };
    }

    private static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "PaperBrush");
        return t;
    }

    private static FrameworkElement Line(string main, string? sub, string? right)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel();
        var m = new TextBlock { Text = main, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        m.SetResourceReference(TextBlock.ForegroundProperty, "PaperBrush");
        left.Children.Add(m);
        if (!string.IsNullOrEmpty(sub)) { var s = Muted(sub); s.FontSize = 12; s.Margin = new Thickness(22, 0, 0, 0); left.Children.Add(s); }
        grid.Children.Add(left);
        if (!string.IsNullOrEmpty(right))
        {
            var r = Muted(right);
            r.FontSize = 12;
            r.VerticalAlignment = VerticalAlignment.Center;
            r.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(r, 1);
            grid.Children.Add(r);
        }
        return grid;
    }

    private static TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MistBrush");
        return t;
    }
}
