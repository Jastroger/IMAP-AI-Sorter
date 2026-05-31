using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace imap_ai_sorter.UI;

internal static class AppIconFactory
{
    public static Icon Create()
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.Transparent);

        using var background = new LinearGradientBrush(
            new Rectangle(0, 0, 32, 32),
            Color.FromArgb(31, 88, 159),
            Color.FromArgb(22, 136, 113),
            LinearGradientMode.ForwardDiagonal);
        graphics.FillRoundedRectangle(background, new Rectangle(2, 2, 28, 28), 7);

        using var envelopePen = new Pen(Color.White, 2.2F)
        {
            LineJoin = LineJoin.Round
        };
        using var envelopeFill = new SolidBrush(Color.FromArgb(244, 248, 252));
        var envelope = new Rectangle(7, 10, 18, 13);
        graphics.FillRoundedRectangle(envelopeFill, envelope, 3);
        graphics.DrawRoundedRectangle(envelopePen, envelope, 3);

        using var foldPen = new Pen(Color.FromArgb(31, 88, 159), 1.7F)
        {
            LineJoin = LineJoin.Round
        };
        graphics.DrawLine(foldPen, 8, 11, 16, 17);
        graphics.DrawLine(foldPen, 24, 11, 16, 17);

        using var sparkBrush = new SolidBrush(Color.FromArgb(255, 215, 84));
        graphics.FillEllipse(sparkBrush, 21, 6, 5, 5);
        graphics.FillEllipse(sparkBrush, 24, 4, 3, 3);

        var handle = bitmap.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}

file static class GraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush, Rectangle bounds, int radius)
    {
        using var path = CreateRoundedRectangle(bounds, radius);
        graphics.FillPath(brush, path);
    }

    public static void DrawRoundedRectangle(this Graphics graphics, Pen pen, Rectangle bounds, int radius)
    {
        using var path = CreateRoundedRectangle(bounds, radius);
        graphics.DrawPath(pen, path);
    }

    private static GraphicsPath CreateRoundedRectangle(Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
