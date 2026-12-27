using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shazim.App.Services;
using Shazim.Core.Models;

namespace Shazim.App.Infrastructure;

/// <summary>In every list of songs: resting the mouse on a song prepares it (<see cref="PlayerService.Warm"/>), so the click plays it at once.</summary>
public static class WarmOnHover
{
    private static readonly DispatcherTimer Rest = new() { Interval = TimeSpan.FromMilliseconds(400) }; // long enough not to look up every song the mouse passes over
    private static Track? _under;

    public static void Register()
    {
        // ContentPresenter: the rows of plain lists (artist page, recent songs).
        foreach (var row in new[] { typeof(ListBoxItem), typeof(ContentPresenter) })
        {
            EventManager.RegisterClassHandler(row, UIElement.MouseEnterEvent, new MouseEventHandler(OnEnter));
            EventManager.RegisterClassHandler(row, UIElement.MouseLeaveEvent, new MouseEventHandler(OnLeave));
        }
        Rest.Tick += (_, _) =>
        {
            Rest.Stop();
            if (_under is { } t) App.Current.Services.GetRequiredService<PlayerService>().Warm(t);
        };
    }

    private static Track? TrackOf(object sender) => (sender as FrameworkElement)?.DataContext switch
    {
        Track t => t,
        TrackItem i => i.Track,
        Views.ArtistView.TopRow r => r.Item.Track,
        Views.PlaylistsView.Row r => r.Item.Track,
        _ => null,
    };

    private static void OnEnter(object sender, MouseEventArgs e)
    {
        if (TrackOf(sender) is not { } t || t == _under) return;
        _under = t;
        Rest.Stop();
        Rest.Start();
    }

    private static void OnLeave(object sender, MouseEventArgs e)
    {
        if (sender is not ListBoxItem || TrackOf(sender) != _under) return;
        _under = null;
        Rest.Stop();
    }
}
