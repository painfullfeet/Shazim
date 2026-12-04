using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Shazim.App.Infrastructure;

/// <summary>
/// Every slider of the app follows the mouse wheel while the pointer is over it: no click needed.
/// A slider whose Tag is <see cref="Custom"/> handles the wheel itself (volume, timeline).
/// </summary>
public static class WheelSliders
{
    public const string Custom = "wheel:custom";

    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Slider), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not Slider s || !s.IsEnabled || Equals(s.Tag, Custom)) return;
        double step = s.SmallChange > 0 ? s.SmallChange : (s.Maximum - s.Minimum) / 20;
        if (s.IsSnapToTickEnabled && s.TickFrequency > 0) step = Math.Max(step, s.TickFrequency);
        s.Value = Math.Clamp(s.Value + Math.Sign(e.Delta) * step, s.Minimum, s.Maximum);
        e.Handled = true;
    }
}
