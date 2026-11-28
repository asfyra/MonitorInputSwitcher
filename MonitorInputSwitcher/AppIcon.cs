using System.Drawing.Drawing2D;

namespace MonitorInputSwitcher;

/// <summary>Draws the app icon in code, so the build needs no image tools.</summary>
internal static class AppIcon
{
    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        float s = size / 32f;

        using var frame = new SolidBrush(Color.FromArgb(40, 44, 52));
        using var screen = new LinearGradientBrush(new RectangleF(4 * s, 5 * s, 24 * s, 15 * s),
            Color.FromArgb(0, 150, 255), Color.FromArgb(0, 90, 200), 90f);
        using var stand = new SolidBrush(Color.FromArgb(90, 96, 108));

        using (var body = RoundedRect(new RectangleF(2 * s, 3 * s, 28 * s, 19 * s), 3 * s)) g.FillPath(frame, body);
        g.FillRectangle(screen, 4 * s, 5 * s, 24 * s, 15 * s);
        g.FillRectangle(stand, 13 * s, 22 * s, 6 * s, 4 * s);
        g.FillRectangle(stand, 8 * s, 26 * s, 16 * s, 3 * s);

        // Two arrows: "switch source".
        using var pen = new Pen(Color.White, Math.Max(1f, 2.2f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLine(pen, 9 * s, 10 * s, 22 * s, 10 * s);
        g.DrawLines(pen, new[] { new PointF(19 * s, 7.5f * s), new PointF(22 * s, 10 * s), new PointF(19 * s, 12.5f * s) });
        g.DrawLine(pen, 23 * s, 15.5f * s, 10 * s, 15.5f * s);
        g.DrawLines(pen, new[] { new PointF(13 * s, 13 * s), new PointF(10 * s, 15.5f * s), new PointF(13 * s, 18 * s) });
        return bmp;
    }

    public static Icon CreateIcon(int size)
    {
        using var bmp = Draw(size);
        var handle = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { NativeMethods.DestroyIcon(handle); }
    }

    /// <summary>Writes a multi-size .ico file with PNG entries.</summary>
    public static void WriteIcoFile(string path, params int[] sizes)
    {
        var images = sizes.Select(size =>
        {
            using var bmp = Draw(size);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return (size, data: ms.ToArray());
        }).ToList();

        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)images.Count);
        var offset = 6 + 16 * images.Count;
        foreach (var (size, data) in images)
        {
            w.Write((byte)(size >= 256 ? 0 : size)); w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(data.Length); w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in images) w.Write(data);
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
