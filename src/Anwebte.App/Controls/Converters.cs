using System.Globalization;
using Anwebte.Core.Model;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Anwebte.App.Controls;

/// <summary>HTTP method → the theme's method color.</summary>
public sealed class MethodBrushConverter : IValueConverter
{
    public static readonly MethodBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ThemeBrushes.Get(MethodTag.ColorKeyFor(value as string));

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BodyModeLabelConverter : IValueConverter
{
    public static readonly BodyModeLabelConverter Instance = new();

    public static string Label(BodyMode m) => m switch
    {
        BodyMode.None => "none",
        BodyMode.FormData => "form-data",
        BodyMode.UrlEncoded => "x-www-form-urlencoded",
        BodyMode.Raw => "raw",
        BodyMode.Binary => "binary",
        BodyMode.GraphQL => "GraphQL",
        _ => m.ToString(),
    };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is BodyMode m ? Label(m) : "";
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True when the bound value equals the parameter (for radio-style choices of enums).</summary>
public sealed class EqualsConverter : IValueConverter
{
    public static readonly EqualsConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Equals(value?.ToString(), parameter?.ToString());

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is string s && targetType.IsEnum ? Enum.Parse(targetType, s) : AvaloniaProperty.UnsetValue;
}
