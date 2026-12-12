using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MusicSync;

public sealed class SmoothScrollViewer : ScrollViewer
{
    double start, target;
    long started;
    bool moving;

    public SmoothScrollViewer()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Unloaded += (_, _) => Stop();
        PreviewMouseDown += (_, _) => Stop();
        PreviewKeyDown += (_, _) => Stop();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        Stop();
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
        start = VerticalOffset;
        // Accumulate rapid ticks, but reverse immediately when the wheel changes direction.
        double origin = moving && (target - start) * distance > 0 ? target : start;
        target = Math.Clamp(origin + distance, 0, ScrollableHeight);
        started = Environment.TickCount64;
        if (moving) return;
        moving = true;
        CompositionTarget.Rendering += Animate;
    }

    void Animate(object? sender, EventArgs e)
    {
        double remaining = Math.Max(0, 1 - (Environment.TickCount64 - started) / 160.0);
        ScrollToVerticalOffset(target + (start - target) * remaining * remaining * remaining);
        if (remaining == 0) Stop();
    }

    void Stop()
    {
        if (!moving) return;
        CompositionTarget.Rendering -= Animate;
        moving = false;
    }
}
