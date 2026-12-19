using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Extensions.DependencyInjection;
using Shazim.Core.Library;
using Track = Shazim.Core.Models.Track;

namespace Shazim.App.Infrastructure;

/// <summary>"Add to a playlist": a menu of the user's playlists plus "New playlist…", opened under a button.</summary>
public static class PlaylistMenu
{
    private static PlaylistService Playlists => App.Current.Services.GetRequiredService<PlaylistService>();

    public static void Open(FrameworkElement anchor, Track track)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = Loc.T("playlist.add_to"), IsEnabled = false, FontWeight = FontWeights.SemiBold });
        foreach (var p in Playlists.All())
        {
            bool inside = p.Tracks.Any(t => PlaylistService.KeyOf(t) == PlaylistService.KeyOf(track));
            var item = new MenuItem
            {
                Header = p.Name + (inside ? "  ✓" : ""),
                IsEnabled = !inside,
                ToolTip = inside ? Loc.T("playlist.already") : Loc.F("playlist.count", p.Tracks.Count),
            };
            var id = p.Id;
            var name = p.Name;
            item.Click += (_, _) => { if (Playlists.Add(id, track)) Flash(anchor, Loc.F("playlist.added", name)); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var create = new MenuItem { Header = Loc.T("playlist.new_ellipsis") };
        if (Application.Current.TryFindResource("IconPlus") is Geometry g)
            create.Icon = new IconView { Data = g, Width = 14, Height = 14 };
        create.Click += (_, _) =>
        {
            if (NamePrompt.Ask(Window.GetWindow(anchor), Loc.T("playlist.new"), "") is { } name)
            {
                var p = Playlists.Create(name, new[] { track });
                Flash(anchor, Loc.F("playlist.added", p.Name));
            }
        };
        menu.Items.Add(create);
        menu.IsOpen = true;
    }

    /// <summary>A short confirmation next to the button, fading out by itself.</summary>
    public static void Flash(FrameworkElement anchor, string text)
    {
        var label = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 7, 12, 7),
            Child = new TextBlock { Text = text, FontSize = 12 },
        };
        ((TextBlock)label.Child).SetResourceReference(TextBlock.ForegroundProperty, "OnSignalBrush");
        label.SetResourceReference(Border.BackgroundProperty, "SignalBrush");
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Top, AllowsTransparency = true, StaysOpen = true,
            Child = label, VerticalOffset = -6, IsHitTestVisible = false,
        };
        popup.IsOpen = true;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400)) { BeginTime = TimeSpan.FromMilliseconds(1400) };
        fade.Completed += (_, _) => popup.IsOpen = false;
        label.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}

/// <summary>A small themed window asking for a name (new playlist, rename).</summary>
public sealed class NamePrompt : Window
{
    private readonly TextBox _box;

    private NamePrompt(Window? owner, string title, string value)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Title = title;

        _box = new TextBox { Text = value, Width = 340, Height = 42, FontSize = 15, Padding = new Thickness(12, 0, 12, 0), MaxLength = PlaylistService.MaxNameLength, VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(_box, title);
        var heading = new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 14) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "PaperBrush");
        var ok = new Button { Content = Loc.T("playlist.ok"), IsDefault = true, Padding = new Thickness(18, 9, 18, 9), Margin = new Thickness(8, 0, 0, 0) };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = Loc.T("playlist.cancel"), IsCancel = true, Padding = new Thickness(18, 9, 18, 9) };
        cancel.SetResourceReference(StyleProperty, "SecondaryButton");
        ok.Click += (_, _) => { if (_box.Text.Trim().Length > 0) DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var panel = new StackPanel();
        panel.Children.Add(heading);
        panel.Children.Add(_box);
        panel.Children.Add(buttons);
        var frame = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(24), BorderThickness = new Thickness(1), Child = panel, Margin = new Thickness(16) };
        frame.SetResourceReference(Border.BackgroundProperty, "NightBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        frame.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5 };
        frame.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Content = frame;
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    /// <summary>The name typed, or null when cancelled.</summary>
    public static string? Ask(Window? owner, string title, string value)
    {
        var w = new NamePrompt(owner, title, value);
        return w.ShowDialog() == true ? PlaylistService.CleanName(w._box.Text) : null;
    }
}
