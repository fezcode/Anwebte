using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace Anwebte.App.Controls;

/// <summary>
/// The ANWEBTE mark: an A whose crossbar leaves as a signal arrow (a request going out). Ink and signal come from the
/// theme. <see cref="Glyph"/> is the same drawing in fixed colors, for the icon files.
/// </summary>
public sealed class Mark : Viewbox
{
    /// <summary>The letter, on a 64×64 canvas.</summary>
    public const string LetterPath = "M 5,56 L 23,8 L 41,56";
    /// <summary>The crossbar and its arrowhead, clear of the letter's right leg.</summary>
    public const string ArrowPath = "M 12,40 L 59,40 M 50,31 L 59,40 L 50,49";
    public const double LetterWidth = 7, ArrowWidth = 6;

    public Mark()
    {
        var canvas = new Canvas { Width = 64, Height = 64 };
        canvas.Children.Add(Stroke(LetterPath, LetterWidth, "PageInk"));
        canvas.Children.Add(Stroke(ArrowPath, ArrowWidth, "SignalFill"));
        Child = canvas;
    }

    static Avalonia.Controls.Shapes.Path Stroke(string data, double width, string brushKey)
    {
        var p = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data), StrokeThickness = width, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        };
        p[!Shape.StrokeProperty] = p.GetResourceObservable(brushKey).ToBinding();
        return p;
    }

    /// <summary>The mark in fixed colors on a 64×64 canvas.</summary>
    public static Canvas Glyph(Color ink, Color signal)
    {
        var canvas = new Canvas { Width = 64, Height = 64 };
        foreach (var (data, width, color) in new[] { (LetterPath, LetterWidth, ink), (ArrowPath, ArrowWidth, signal) })
            canvas.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(data), StrokeThickness = width, Stroke = new SolidColorBrush(color),
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            });
        return canvas;
    }
}
