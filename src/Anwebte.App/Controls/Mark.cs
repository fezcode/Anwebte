using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace Anwebte.App.Controls;

/// <summary>The ANWEBTE mark: WHDM's warhead turned to fly right, with a signal band and speed lines.</summary>
public sealed class Mark : Viewbox
{
    public Mark()
    {
        var canvas = new Canvas { Width = 64, Height = 64 };
        var body = new Canvas { Width = 64, Height = 64, RenderTransform = new TransformGroup { Children = { new RotateTransform(-90, 0, 0), new TranslateTransform(4, 0) } }, RenderTransformOrigin = RelativePoint.Center };
        body.Children.Add(MakeShape("M 24,11 C 24,7 26,6 28,6 L 36,6 C 38,6 40,7 40,11 L 40,36 C 40,46 36,52 32,58 C 28,52 24,46 24,36 Z", "PageInk"));
        body.Children.Add(MakeShape("M 23,9 L 14,17 L 14,25 L 23,21 Z M 41,9 L 50,17 L 50,25 L 41,21 Z", "PageInk"));
        body.Children.Add(MakeShape("M 24,27 L 40,27 L 40,33 L 24,33 Z", "SignalFill"));
        canvas.Children.Add(body);
        foreach (var (x1, y, x2) in new[] { (6, 25, 11), (4, 32, 9), (6, 39, 11) })
        {
            var line = new Line { StartPoint = new Point(x1, y), EndPoint = new Point(x2, y), StrokeThickness = 2.4, StrokeLineCap = PenLineCap.Round };
            line[!Shape.StrokeProperty] = line.GetResourceObservable("MutedInk").ToBinding();
            canvas.Children.Add(line);
        }
        Child = canvas;
    }

    static Avalonia.Controls.Shapes.Path MakeShape(string data, string brushKey)
    {
        var p = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data) };
        p[!Shape.FillProperty] = p.GetResourceObservable(brushKey).ToBinding();
        return p;
    }
}
