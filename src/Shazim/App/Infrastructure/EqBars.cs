using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Shazim.App.Infrastructure;

/// <summary>Three small bars bouncing like an equaliser: "this is the track playing".</summary>
public sealed class EqBars : StackPanel
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(EqBars), new PropertyMetadata(false, (d, _) => ((EqBars)d).Update()));

    private readonly ScaleTransform[] _scales = new ScaleTransform[3];
    private static readonly double[] Periods = { 0.42, 0.58, 0.36 };

    public EqBars()
    {
        Orientation = Orientation.Horizontal;
        IsHitTestVisible = false;
        for (int i = 0; i < 3; i++)
        {
            _scales[i] = new ScaleTransform(1, 0.4);
            var bar = new Rectangle
            {
                Width = 3, Height = 14, Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0), RadiusX = 1.5, RadiusY = 1.5,
                VerticalAlignment = VerticalAlignment.Bottom, RenderTransformOrigin = new Point(0.5, 1), RenderTransform = _scales[i]
            };
            bar.SetResourceReference(Shape.FillProperty, "WaveBrush");
            Children.Add(bar);
        }
        Loaded += (_, _) => Update();
        Unloaded += (_, _) => { foreach (var s in _scales) s.BeginAnimation(ScaleTransform.ScaleYProperty, null); };
    }

    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    private void Update()
    {
        for (int i = 0; i < 3; i++)
        {
            // Endless animations run at 30 images a second here and elsewhere, not at the 144 or 240 of a fast screen.
            if (IsActive && !Shell.ReduceMotion && IsLoaded)
            {
                var dance = new DoubleAnimation(0.25, 1, TimeSpan.FromSeconds(Periods[i]))
                {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                Timeline.SetDesiredFrameRate(dance, 30);
                _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, dance);
            }
            else
            {
                _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _scales[i].ScaleY = IsActive ? 0.7 : 0.4;
            }
        }
    }
}
