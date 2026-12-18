using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Anwebte.App.Tests;

/// <summary>
/// Makes src/Anwebte.App/Assets/icon.ico (16-256 px) and icon.png from the Mark: the A-and-arrow on an olive tile, so it
/// reads on light and dark taskbars. Runs only with ANWEBTE_ICON=1.
/// </summary>
public class IconAssetTests
{
    static readonly Color Tile = Color.Parse("#262B22"), Edge = Color.Parse("#3A4032"), Ink = Color.Parse("#E9EBE1"), Signal = Color.Parse("#F2C230");

    static byte[] Png(int size)
    {
        // Small sizes give the mark more of the tile, so its strokes stay readable.
        var inset = size <= 24 ? 0.06 : 0.12;
        var tile = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.21), Background = new SolidColorBrush(Tile),
            BorderBrush = size >= 32 ? new SolidColorBrush(Edge) : null, BorderThickness = new Thickness(size >= 32 ? Math.Max(1, size / 64.0) : 0),
            Child = new Viewbox { Margin = new Thickness(size * inset), Child = Controls.Mark.Glyph(Ink, Signal) },
        };
        tile.Measure(new Size(size, size));
        tile.Arrange(new Rect(0, 0, size, size));
        using var bmp = new RenderTargetBitmap(new PixelSize(size, size));
        bmp.Render(tile);
        using var ms = new MemoryStream();
        bmp.Save(ms);
        return ms.ToArray();
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Make_Icon_Files()
    {
        if (Environment.GetEnvironmentVariable("ANWEBTE_ICON") != "1") return;
        var assets = Path.GetFullPath(Path.Combine(ShellLayoutTests.ArtifactDir, "..", "src", "Anwebte.App", "Assets"));
        int[] sizes = [16, 20, 24, 32, 48, 64, 128, 256];
        var images = sizes.Select(Png).ToList();
        using (var ico = new BinaryWriter(File.Create(Path.Combine(assets, "icon.ico"))))
        {
            ico.Write((short)0); ico.Write((short)1); ico.Write((short)sizes.Length);
            var offset = 6 + 16 * sizes.Length;
            for (var i = 0; i < sizes.Length; i++)
            {
                ico.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); ico.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                ico.Write((byte)0); ico.Write((byte)0); ico.Write((short)1); ico.Write((short)32);
                ico.Write(images[i].Length); ico.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) ico.Write(img);
        }
        File.WriteAllBytes(Path.Combine(assets, "icon.png"), images[^1]);
        File.WriteAllBytes(Path.Combine(ShellLayoutTests.ArtifactDir, "icon-32.png"), images[3]);
        File.WriteAllBytes(Path.Combine(ShellLayoutTests.ArtifactDir, "icon-16.png"), images[0]);
        Assert.True(new FileInfo(Path.Combine(assets, "icon.ico")).Length > 1000);
    }
}
