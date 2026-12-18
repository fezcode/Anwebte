using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace Anwebte.App.Controls;

/// <summary>Tree depth → left margin.</summary>
public sealed class LevelIndentConverter : IValueConverter
{
    public double Indent { get; set; } = 16;
    public double Left { get; set; } = 6;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new Thickness(Left + (value is int level ? level : 0) * Indent, 0, 0, 0);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
