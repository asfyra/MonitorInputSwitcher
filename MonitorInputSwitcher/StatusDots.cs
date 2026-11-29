using System.Drawing.Drawing2D;

namespace MonitorInputSwitcher;

/// <summary>Power symbols (⏻) for the menu's left image column: green = display in use, gray = not in use.</summary>
internal static class StatusDots
{
    // Drawn at 32 px; the menu scales images down to its image size (16 px at 100%), which keeps them sharp at high DPI.
    private static readonly Lazy<Bitmap> On = new(() => Draw(Color.FromArgb(16, 160, 72)));
    private static readonly Lazy<Bitmap> Off = new(() => Draw(Color.FromArgb(150, 150, 150)));

    public static Image For(bool on) => on ? On.Value : Off.Value;

    private static Bitmap Draw(Color color)
    {
        const int size = 32;
        const float ring = 20f, stroke = 3.6f, center = size / 2f;
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };

        // Ring with a gap at the top (GDI+ angles run clockwise from 3 o'clock; 270° is 12 o'clock).
        var top = center - ring / 2f + 1f;
        g.DrawArc(pen, center - ring / 2f, top, ring, ring, 270f + 40f, 360f - 80f);
        // Line through the gap, from above the ring to near its middle.
        g.DrawLine(pen, center, top - 2.5f, center, top + ring * 0.42f);
        return bmp;
    }
}
