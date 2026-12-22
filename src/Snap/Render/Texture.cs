using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DalamudSnap.Render;

/// <summary>A picture in memory: RGBA, 8 bits each, rows without padding.</summary>
public sealed class Texture(int width, int height, byte[] rgba)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Rgba { get; } = rgba;

    private static readonly Dictionary<ulong, Texture> All = [];
    private static ulong last = 1000;

    /// <summary>Makes it drawable and gives its ImGui texture id.</summary>
    public ulong Register()
    {
        All[++last] = this;
        return last;
    }

    public static Texture? Find(ulong id) => All.GetValueOrDefault(id);

    /// <summary>A picture file (png, jpg, bmp, gif).</summary>
    public static Texture FromImage(Stream stream)
    {
        using var bitmap = new Bitmap(stream);
        return FromBitmap(bitmap);
    }

    public static Texture FromBitmap(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var pixels = new byte[bitmap.Width * bitmap.Height * 4];
        for (int y = 0; y < bitmap.Height; y++)
            Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * bitmap.Width * 4, bitmap.Width * 4);
        bitmap.UnlockBits(data);
        return FromBgra(bitmap.Width, bitmap.Height, pixels);
    }

    /// <summary>Takes over <paramref name="bgra"/> and turns it round.</summary>
    public static Texture FromBgra(int width, int height, byte[] bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
            (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
        return new Texture(width, height, bgra);
    }

    public void SavePng(string path)
    {
        using var bitmap = ToBitmap();
        bitmap.Save(path, ImageFormat.Png);
    }

    public Bitmap ToBitmap()
    {
        var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        var row = new byte[Width * 4];
        for (int y = 0; y < Height; y++)
        {
            Array.Copy(Rgba, y * row.Length, row, 0, row.Length);
            for (int i = 0; i < row.Length; i += 4)
                (row[i], row[i + 2]) = (row[i + 2], row[i]);
            Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
        }
        bitmap.UnlockBits(data);
        return bitmap;
    }
}
