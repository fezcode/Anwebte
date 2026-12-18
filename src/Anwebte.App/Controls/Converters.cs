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

/// <summary>Enum values as words: LessThan → "less than", JsonPath → "JSONPath".</summary>
public sealed class EnumLabelConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly EnumLabelConverter Instance = new();

    public static string Label(object? value)
    {
        var name = value?.ToString() ?? "";
        switch (name)
        {
            case "JsonPath": return "JSONPath";
            case "XPath": return "XPath";
            case "IsType": return "is type";
            case "NotEquals": return "not equals";
        }
        var sb = new System.Text.StringBuilder();
        foreach (var ch in name)
        {
            if (char.IsUpper(ch) && sb.Length > 0) sb.Append(' ');
            sb.Append(sb.Length == 0 ? ch : char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => Label(value);
    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A fraction (0–1) times the pixel size in the parameter: bar heights.</summary>
public sealed class ScaleConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly ScaleConverter Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is double d && double.TryParse(parameter?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var px)
            ? Math.Max(d > 0 ? 2 : 0, d * px) : 0.0;
    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
