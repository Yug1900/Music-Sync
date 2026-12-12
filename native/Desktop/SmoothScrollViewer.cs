using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MusicSync;

public sealed class SmoothScrollViewer : ScrollViewer
{
    readonly TranslateTransform slide = new();
    double? pending;

    public SmoothScrollViewer()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Unloaded += (_, _) => Stop();
        PreviewKeyDown += (_, _) => Stop();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        Stop();
        if (oldContent is UIElement oldPage) oldPage.ClearValue(RenderTransformProperty);
        if (newContent is UIElement page) page.RenderTransform = slide;
        base.OnContentChanged(oldContent, newContent);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        int lines = SystemParameters.WheelScrollLines;
        if (!SystemParameters.ClientAreaAnimation || ScrollableHeight <= 0 || lines == 0)
        {
            Stop();
            base.OnMouseWheel(e);
            return;
        }

        e.Handled = true;
        double distance = -e.Delta / 120.0 * (lines < 0 ? ViewportHeight : lines * 16.0);
        double visible = VerticalOffset - slide.Y;
        double destination = pending ?? VerticalOffset;
        // Accumulate wheel ticks, but reverse from the position currently on screen.
        double origin = (destination - visible) * distance > 0 ? destination : visible;
        double target = Math.Clamp(origin + distance, 0, ScrollableHeight);
        if (target == destination) return;
        pending = target == VerticalOffset ? null : target;
        ScrollToVerticalOffset(target);
    }

    protected override void OnScrollChanged(ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0)
        {
            // Lay out the destination once and let WPF animate just the visual offset.
            if (pending == e.VerticalOffset)
            {
                double offset = slide.Y + e.VerticalChange;
                Stop();
                slide.Y = offset;
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(
                    offset, 0, TimeSpan.FromMilliseconds(190))
                {
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
                });
            }
            else Stop();
        }
        base.OnScrollChanged(e);
    }

    void Stop()
    {
        pending = null;
        slide.BeginAnimation(TranslateTransform.YProperty, null);
        slide.Y = 0;
    }
}
