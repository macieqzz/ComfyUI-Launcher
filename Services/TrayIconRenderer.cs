using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ComfyLauncher.Services;

public static class TrayIconRenderer
{
    public static Icon CreateProgressIcon(int percent)
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.Transparent);

        using var track = new Pen(Color.FromArgb(120, 160, 160, 160), 5f);
        graphics.DrawEllipse(track, 3.5f, 3.5f, 25f, 25f);

        using var arc = new Pen(Color.FromArgb(255, 46, 204, 113), 5f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        graphics.DrawArc(arc, 3.5f, 3.5f, 25f, 25f, -90f, Math.Clamp(percent, 0, 100) * 3.6f);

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
