using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Anwebte.App.Controls;

/// <summary>Draws one bar from <see cref="Start"/> to Start+<see cref="Fraction"/> of its width (timing breakdowns).</summary>
public sealed class FractionBar : Control
{
    public static readonly StyledProperty<double> StartProperty = AvaloniaProperty.Register<FractionBar, double>(nameof(Start));
    public static readonly StyledProperty<double> FractionProperty = AvaloniaProperty.Register<FractionBar, double>(nameof(Fraction));
    public static readonly StyledProperty<string?> BrushKeyProperty = AvaloniaProperty.Register<FractionBar, string?>(nameof(BrushKey));

    static FractionBar() => AffectsRender<FractionBar>(StartProperty, FractionProperty, BrushKeyProperty);

    public double Start { get => GetValue(StartProperty); set => SetValue(StartProperty, value); }
    public double Fraction { get => GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public string? BrushKey { get => GetValue(BrushKeyProperty); set => SetValue(BrushKeyProperty, value); }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Math.Min(Bounds.Height, 12);
        var y = (Bounds.Height - h) / 2;
        context.DrawRectangle(ThemeBrushes.Get("TrackFill"), null, new RoundedRect(new Rect(0, y + h / 2 - 1, w, 2)));
        var width = Math.Max(Fraction * w, Fraction > 0 ? 2 : 0);
        if (width > 0) context.DrawRectangle(ThemeBrushes.Get(BrushKey ?? "SignalFill"), null, new RoundedRect(new Rect(Start * w, y, width, h), 2));
    }
}

/// <summary>Resource key → brush; with parameter "fill" the brush at 18% (tag fills).</summary>
public sealed class ResourceBrushConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly ResourceBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        var brush = ThemeBrushes.Get(value as string ?? "FaintInk");
        return parameter as string == "fill" && brush is ISolidColorBrush s ? new SolidColorBrush(s.Color, 0.18) : brush;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
