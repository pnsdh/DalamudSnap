using System.Drawing;
using System.Drawing.Drawing2D;

namespace DalamudSnap.Render;

/// <summary>Finished pictures put side by side and compared.</summary>
internal static class Pictures
{
    /// <summary>The share of pixels that differ by more than a rounding; a different size counts as all of them.</summary>
    public static double Changed(Texture a, Texture b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            return 1;
        int different = 0;
        for (int i = 0; i < a.Rgba.Length; i += 4)
            if (Math.Abs(a.Rgba[i] - b.Rgba[i]) + Math.Abs(a.Rgba[i + 1] - b.Rgba[i + 1]) + Math.Abs(a.Rgba[i + 2] - b.Rgba[i + 2]) > 12)
                different++;
        return different / (a.Rgba.Length / 4.0);
    }

    public static Texture Sheet(IReadOnlyList<Texture> pictures, int columns, float scale)
    {
        var rows = pictures.Chunk(columns).ToList();
        int width = rows.Max(r => r.Sum(p => (int)(p.Width * scale))), height = rows.Sum(r => r.Max(p => (int)(p.Height * scale)));
        using var sheet = new Bitmap(width, height);
        using (var g = Graphics.FromImage(sheet))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.FromArgb(42, 56, 51));
            int y = 0;
            foreach (var row in rows)
            {
                int x = 0;
                foreach (var picture in row)
                {
                    using var bitmap = picture.ToBitmap();
                    g.DrawImage(bitmap, new Rectangle(x, y, (int)(picture.Width * scale), (int)(picture.Height * scale)));
                    x += (int)(picture.Width * scale);
                }
                y += row.Max(p => (int)(p.Height * scale));
            }
        }
        return Texture.FromBitmap(sheet);
    }
}
