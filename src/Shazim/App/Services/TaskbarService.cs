using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using Shazim.App.Infrastructure;
using Shazim.Core.Services;

namespace Shazim.App.Services;

/// <summary>
/// Windows taskbar: Previous / Play-Pause / Next buttons in the window's thumbnail, and a jump list
/// (right click on the taskbar icon) with "Shazam now", Auto Shazim and the main pages.
/// </summary>
public static class TaskbarService
{
    /// <summary>Adds the three player buttons to the thumbnail of <paramref name="window"/>.</summary>
    public static void AttachThumbButtons(Window window, PlayerService player)
    {
        var prev = Button("IconSkipBackFill", Loc.T("taskbar.previous"), player.Previous);
        var play = Button("IconPlayFill", Loc.T("taskbar.play"), player.TogglePlay);
        var next = Button("IconSkipForwardFill", Loc.T("taskbar.next"), () => player.Next());
        window.TaskbarItemInfo ??= new TaskbarItemInfo();
        window.TaskbarItemInfo.ThumbButtonInfos = new ThumbButtonInfoCollection { prev, play, next };

        void Sync()
        {
            bool has = player.Current != null;
            foreach (var b in new[] { prev, play, next }) b.IsEnabled = has;
            play.ImageSource = Icon(player.IsPlaying ? "IconPauseFill" : "IconPlayFill");
            play.Description = Loc.T(player.IsPlaying ? "taskbar.pause" : "taskbar.play");
        }
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerService.IsPlaying) or nameof(PlayerService.Current))
                window.Dispatcher.BeginInvoke(Sync);
        };
        Sync();
    }

    /// <summary>Sets the jump list (in the UI language). Safe to call again after a language change.</summary>
    public static void ApplyJumpList()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        JumpTask Task(string key, string arg, int icon = 0) => new()
        {
            Title = Loc.T(key), Description = Loc.T(key), ApplicationPath = exe, Arguments = arg, IconResourcePath = exe, IconResourceIndex = icon,
        };
        var list = new JumpList { ShowFrequentCategory = false, ShowRecentCategory = false };
        list.JumpItems.Add(Task("taskbar.shazam_now", "--" + LaunchCommand.Shazam));
        list.JumpItems.Add(Task("taskbar.auto", "--" + LaunchCommand.Auto));
        foreach (var page in new[] { "library", "search", "playlists", "stats" })
            list.JumpItems.Add(new JumpTask
            {
                Title = Loc.T("taskbar.page_" + page), Description = Loc.T("taskbar.page_" + page), ApplicationPath = exe,
                Arguments = "--page=" + page, IconResourcePath = exe, CustomCategory = Loc.T("taskbar.pages"),
            });
        try
        {
            JumpList.SetJumpList(Application.Current, list);
            list.Apply();
        }
        catch (Exception) { /* the jump list is a nicety: never fail start-up for it */ }
    }

    private static ThumbButtonInfo Button(string icon, string tip, Action click)
    {
        var b = new ThumbButtonInfo { ImageSource = Icon(icon), Description = tip, DismissWhenClicked = false };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A white 16 px picture of an icon geometry (the thumbnail toolbar is always dark).</summary>
    private static ImageSource? Icon(string key)
    {
        if (Application.Current.TryFindResource(key) is not Geometry g) return null;
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 256, 256))));
        drawing.Children.Add(new GeometryDrawing(Brushes.White, null, g));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
