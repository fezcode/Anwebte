using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Anwebte.App.Controls;

/// <summary>
/// One measure over time: a 2 px line in the theme's ink for that measure (SignalInk by default; status inks only for
/// errors), its own axis from 0 to the maximum, the maximum and the span labelled.
/// </summary>
public sealed class LineChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty = AvaloniaProperty.Register<LineChart, IReadOnlyList<double>?>(nameof(Values));
    public static readonly StyledProperty<string?> BrushKeyProperty = AvaloniaProperty.Register<LineChart, string?>(nameof(BrushKey));
    public static readonly StyledProperty<string?> UnitProperty = AvaloniaProperty.Register<LineChart, string?>(nameof(Unit));

    static LineChart() => AffectsRender<LineChart>(ValuesProperty, BrushKeyProperty, UnitProperty);

    public IReadOnlyList<double>? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public string? BrushKey { get => GetValue(BrushKeyProperty); set => SetValue(BrushKeyProperty, value); }
    public string? Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    public override void Render(DrawingContext context)
    {
        const double left = 44, bottom = 16, top = 8, right = 6;
        var w = Bounds.Width;
        var h = Bounds.Height;
        var rule = new Pen(ThemeBrushes.Get("Rule"), 1);
        context.DrawLine(rule, new Point(left, h - bottom), new Point(w - right, h - bottom));
        context.DrawLine(rule, new Point(left, top), new Point(left, h - bottom));
        var values = Values ?? [];
        var max = values.Count == 0 ? 1 : Math.Max(1e-9, values.Max());
        Label(context, max.ToString(max >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture) + (Unit ?? ""), new Point(left - 4, top - 2), right: true);
        Label(context, "0", new Point(left - 4, h - bottom - 10), right: true);
        Label(context, $"{values.Count} s", new Point(w - right, h - bottom + 1), right: true);
        if (values.Count < 2) return;
        var step = (w - left - right) / (values.Count - 1);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            for (var i = 0; i < values.Count; i++)
            {
                var p = new Point(left + i * step, h - bottom - values[i] / max * (h - bottom - top));
                if (i == 0) g.BeginFigure(p, false); else g.LineTo(p);
            }
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(ThemeBrushes.Get(BrushKey ?? "SignalInk"), 2, lineJoin: PenLineJoin.Round), geometry);
    }

    static void Label(DrawingContext context, string text, Point at, bool right)
    {
        var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, ThemeBrushes.Get("FaintInk"));
        context.DrawText(f, right ? new Point(at.X - f.Width, at.Y) : at);
    }
}
