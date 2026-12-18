using System.Globalization;
using System.Reflection;
using Avalonia.Media;
using Piml;

namespace Anwebte.App.Theming;

public sealed class ThemeException(string message) : Exception(message);

/// <summary>Resource key → color for one variant (dark or light) of a theme.</summary>
public sealed record ThemePalette(IReadOnlyDictionary<string, Color> Colors);

/// <summary>
/// A theme file: a name and a dark and light palette. Keys in the file are snake_case (<c>signal_fill</c>);
/// resource keys are PascalCase (<c>SignalFill</c>). Missing keys fall back to the olive theme.
/// </summary>
public sealed record ThemeFile(string Id, string Name, ThemePalette Dark, ThemePalette Light)
{
    /// <summary>Every resource key a theme provides, in file order.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        "ChromeFill", "ListFill", "HeaderFill", "RowHover", "RowSelected", "Rule", "TrackFill", "PageInk", "MutedInk",
        "FaintInk", "SignalFill", "SignalInk", "OnSignal", "FieldFill",
        "MethodGet", "MethodPost", "MethodPut", "MethodPatch", "MethodDelete", "MethodHead", "MethodOptions", "MethodOther",
        "StatusOk", "StatusRedirect", "StatusClientError", "StatusServerError",
        "SynKey", "SynString", "SynNumber", "SynBool", "SynPunct", "SynVariable",
    ];

    /// <summary>The surfaces whose translucency the glass setting scales.</summary>
    public static readonly IReadOnlySet<string> GlassKeys = new HashSet<string> { "ChromeFill", "ListFill", "HeaderFill" };

    static readonly string[] BuiltinIds = ["olive", "mist", "slate", "sand", "high-contrast"];
    static IReadOnlyList<ThemeFile>? _builtins;

    public static IReadOnlyList<ThemeFile> Builtins() => _builtins ??= BuiltinIds.Select(id => Parse(id, ReadBuiltin(id), fallback: null)).ToList();

    public static ThemeFile Olive => Builtins()[0];

    static string ReadBuiltin(string id)
    {
        var asm = typeof(ThemeFile).Assembly;
        var name = asm.GetManifestResourceNames().Single(n => n.EndsWith($".BuiltinThemes.{id}.piml", StringComparison.Ordinal));
        using var s = asm.GetManifestResourceStream(name)!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public static ThemeFile Parse(string id, string text) => Parse(id, text, Olive);

    static ThemeFile Parse(string id, string text, ThemeFile? fallback)
    {
        PimlObject root;
        try { root = Piml.Piml.Parse(text); }
        catch (PimlException e) { throw new ThemeException($"{id}: {e.Message}"); }
        var name = root.TryGetValue("name", out var n) && n is PimlString ns ? ns.Value : id;
        return new ThemeFile(id, name,
            ReadPalette(root, "dark", fallback?.Dark),
            ReadPalette(root, "light", fallback?.Light));
    }

    static ThemePalette ReadPalette(PimlObject root, string variant, ThemePalette? fallback)
    {
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        var section = root.TryGetValue(variant, out var node) ? node as PimlObject : null;
        foreach (var key in Keys)
        {
            var fileKey = ToSnake(key);
            if (section is not null && section.TryGetValue(fileKey, out var v))
            {
                var text = v switch
                {
                    PimlString s => s.Value,
                    PimlInteger i => i.Value.ToString(CultureInfo.InvariantCulture).PadLeft(6, '0'),
                    _ => null,
                };
                if (text is null || !TryColor(text, out var c)) throw new ThemeException($"{variant}.{fileKey}: \"{text}\" is not a color");
                colors[key] = c;
            }
            else if (fallback is not null) colors[key] = fallback.Colors[key];
            else throw new ThemeException($"{variant}.{fileKey} is missing");
        }
        return new ThemePalette(colors);
    }

    static bool TryColor(string text, out Color color)
    {
        var t = text.Trim();
        if (!t.StartsWith('#')) t = "#" + t;
        return Color.TryParse(t, out color) && t.Length is 7 or 9;
    }

    public static string ToSnake(string pascal)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in pascal)
        {
            if (char.IsUpper(ch) && sb.Length > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    // ---- color math ----

    /// <summary>Blends a translucent color over an opaque backdrop.</summary>
    public static Color Composite(Color top, Color backdrop)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte b) => (byte)Math.Round(t * a + b * (1 - a));
        return Color.FromRgb(Mix(top.R, backdrop.R), Mix(top.G, backdrop.G), Mix(top.B, backdrop.B));
    }

    public static double Luminance(Color c)
    {
        static double Ch(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    /// <summary>WCAG contrast ratio of two opaque colors.</summary>
    public static double Contrast(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
