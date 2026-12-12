using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MusicSync;

internal static class TrayArtwork
{
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    public static Icon Create(TrayState state)
    {
        using var bitmap = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(state switch
        {
            TrayState.Syncing => Color.FromArgb(113, 194, 255),
            TrayState.Attention => Color.FromArgb(255, 193, 70),
            TrayState.Failed => Color.FromArgb(255, 107, 112),
            TrayState.Ready => Color.FromArgb(210, 215, 223),
            _ => Color.FromArgb(202, 237, 149)
        });
        g.FillEllipse(fill, 0, 0, 32, 32);
        using var ink = new Pen(Color.FromArgb(22, 27, 33), 3.5f)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
        };
        switch (state)
        {
            case TrayState.Syncing:
                g.DrawArc(ink, 7, 7, 18, 18, 0, 290);
                g.FillPolygon(ink.Brush, new Point[] { new(17, 3), new(26, 11), new(15, 13) });
                break;
            case TrayState.Attention:
                g.DrawLine(ink, 16, 7, 16, 17);
                g.FillEllipse(ink.Brush, 13.5f, 21, 5, 5);
                break;
            case TrayState.Failed:
                g.DrawLine(ink, 9, 9, 23, 23);
                g.DrawLine(ink, 9, 23, 23, 9);
                break;
            case TrayState.Success:
                g.DrawLines(ink, new Point[] { new(7, 16), new(13, 22), new(25, 10) });
                break;
            default:
                g.DrawLine(ink, 9, 12, 9, 20);
                g.DrawLine(ink, 16, 6, 16, 26);
                g.DrawLine(ink, 23, 10, 23, 22);
                break;
        }
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }
}
