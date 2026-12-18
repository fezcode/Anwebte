using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Anwebte.App.Tests;

/// <summary>Reads pixels from a captured headless frame.</summary>
public sealed class Pixel
{
    readonly byte[] _data;
    public int Width { get; }
    public int Height { get; }

    public Pixel(WriteableBitmap bmp)
    {
        using var fb = bmp.Lock();
        Width = fb.Size.Width;
        Height = fb.Size.Height;
        _data = new byte[fb.RowBytes * Height];
        System.Runtime.InteropServices.Marshal.Copy(fb.Address, _data, 0, _data.Length);
        Stride = fb.RowBytes;
        Format = fb.Format;
    }

    int Stride { get; }
    PixelFormat Format { get; }

    public Color At(int x, int y)
    {
        var i = y * Stride + x * 4;
        return Format == PixelFormat.Rgba8888
            ? Color.FromArgb(_data[i + 3], _data[i], _data[i + 1], _data[i + 2])
            : Color.FromArgb(_data[i + 3], _data[i + 2], _data[i + 1], _data[i]);
    }

    public static bool Near(Color a, Color b, int tolerance = 3) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    /// <summary>Rows (y) in column x whose pixel matches the color.</summary>
    public IEnumerable<int> RowsMatching(int x, Color c, int tolerance = 3) =>
        Enumerable.Range(0, Height).Where(y => Near(At(x, y), c, tolerance));

    /// <summary>Columns (x) in row y whose pixel matches the color.</summary>
    public IEnumerable<int> ColumnsMatching(int y, Color c, int tolerance = 3) =>
        Enumerable.Range(0, Width).Where(x => Near(At(x, y), c, tolerance));

    public void Save(WriteableBitmap bmp, string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        bmp.Save(path);
    }
}
