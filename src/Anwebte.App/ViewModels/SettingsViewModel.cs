using System.Globalization;
using Anwebte.App.Theming;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Piml;

namespace Anwebte.App.ViewModels;

public sealed record Swatch(string Name, Color Color)
{
    public IBrush Brush => new SolidColorBrush(Color);
}

/// <summary>App-wide preferences in %APPDATA%\fezcode\Anwebte\settings.piml.</summary>
public sealed class AppSettings
{
    public string ThemeId { get; set; } = "olive";
    public AppearanceMode Mode { get; set; } = AppearanceMode.System;
    public Color? Accent { get; set; }
    public double Glass { get; set; } = 1;
    public int DefaultTimeoutMs { get; set; } = 30000;
    public bool ResponseBeside { get; set; }

    public static AppSettings Load(AppPaths paths)
    {
        var s = new AppSettings();
        if (!File.Exists(paths.Settings)) return s;
        try
        {
            var root = Piml.Piml.Parse(File.ReadAllText(paths.Settings));
            s.ThemeId = PimlMap.Str(root, "theme") ?? s.ThemeId;
            if (Enum.TryParse<AppearanceMode>(PimlMap.Str(root, "appearance"), true, out var mode)) s.Mode = mode;
            if (PimlMap.Str(root, "accent") is { Length: > 0 } a && Color.TryParse(a.StartsWith('#') ? a : "#" + a, out var c)) s.Accent = c;
            if (root.TryGetValue("glass", out var g)) s.Glass = g switch { PimlFloat f => f.Value, PimlInteger i => i.Value, _ => 1 };
            s.DefaultTimeoutMs = (int)(PimlMap.Long(root, "default_timeout_ms") ?? 30000);
            s.ResponseBeside = PimlMap.Bool(root, "response_beside", false);
        }
        catch (PimlException) { }
        return s;
    }

    public void Save(AppPaths paths)
    {
        var root = new PimlObject
        {
            { "theme", new PimlString(ThemeId) },
            { "appearance", new PimlString(Mode.ToString().ToLowerInvariant()) },
            { "glass", Math.Round(Glass, 3) },
            { "default_timeout_ms", DefaultTimeoutMs },
            { "response_beside", ResponseBeside },
        };
        if (Accent is { } a) root.Add("accent", new PimlString(a.ToString()));
        AtomicFile.WriteAllText(paths.Settings, Piml.Piml.Write(root));
    }

    public void ApplyTo(ThemeManager themes)
    {
        themes.ThemeId = ThemeId;
        themes.Mode = Mode;
        themes.AccentOverride = Accent;
        themes.Glass = Glass;
    }

    public static AppSettings From(ThemeManager themes, AppSettings? previous = null) => new()
    {
        ThemeId = themes.ThemeId, Mode = themes.Mode, Accent = themes.AccentOverride, Glass = themes.Glass,
        DefaultTimeoutMs = previous?.DefaultTimeoutMs ?? 30000, ResponseBeside = previous?.ResponseBeside ?? false,
    };

    /// <summary>Raised after settings are saved, for open windows to pick up layout and timeout changes.</summary>
    public static event Action<AppSettings>? Changed;

    /// <summary>The settings in effect for this process.</summary>
    public static AppSettings Current { get; set; } = new();

    public static void RaiseChanged(AppSettings s)
    {
        Current = s;
        Changed?.Invoke(s);
    }
}

/// <summary>The settings overlay, WHDM style: theme, appearance, app color swatches, glass, request defaults.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    readonly ThemeManager _themes;
    readonly AppPaths _paths;
    readonly AppSettings _settings;
    bool _loading;

    public SettingsViewModel(ThemeManager themes, AppPaths paths)
    {
        _themes = themes;
        _paths = paths;
        _settings = AppSettings.Load(paths);
        _loading = true;
        SelectedTheme = themes.Themes.FirstOrDefault(t => t.Id == themes.ThemeId) ?? ThemeFile.Olive;
        SelectedMode = themes.Mode;
        GlassPercent = Math.Round(themes.Glass * 30);
        CustomAccent = themes.AccentOverride?.ToString() ?? "";
        DefaultTimeoutMs = _settings.DefaultTimeoutMs.ToString(CultureInfo.InvariantCulture);
        ResponseBeside = _settings.ResponseBeside;
        _loading = false;
    }

    public IReadOnlyList<ThemeFile> Themes => _themes.Themes;
    public static IReadOnlyList<AppearanceMode> Modes { get; } = Enum.GetValues<AppearanceMode>();

    /// <summary>WHDM's app colors.</summary>
    public IReadOnlyList<Swatch> Swatches { get; } =
    [
        new("Yellow", Color.Parse("#F2C230")), new("Orange", Color.Parse("#F08A3C")), new("Red", Color.Parse("#E5544B")),
        new("Green", Color.Parse("#6CC98A")), new("Blue", Color.Parse("#4DB3E0")), new("Purple", Color.Parse("#A98BF0")),
    ];

    [ObservableProperty] ThemeFile? _selectedTheme;
    [ObservableProperty] AppearanceMode _selectedMode;
    [ObservableProperty] double _glassPercent;
    [ObservableProperty] string _customAccent = "";
    [ObservableProperty] string _defaultTimeoutMs = "30000";
    [ObservableProperty] bool _responseBeside;
    [ObservableProperty] int _section;

    public string GlassText => $"{GlassPercent:0}%";

    partial void OnSelectedThemeChanged(ThemeFile? value)
    {
        if (value is null) return;
        _themes.ThemeId = value.Id;
        // A theme brings its own signal color; picking one clears an accent override.
        if (!_loading) { _themes.AccentOverride = null; CustomAccent = ""; }
        Apply();
    }

    partial void OnSelectedModeChanged(AppearanceMode value)
    {
        _themes.Mode = value;
        Apply();
    }

    partial void OnGlassPercentChanged(double value)
    {
        _themes.Glass = Math.Clamp(value, 0, 60) / 30.0;
        OnPropertyChanged(nameof(GlassText));
        Apply();
    }

    partial void OnCustomAccentChanged(string value)
    {
        if (_loading) return;
        var v = value.Trim();
        if (v.Length == 0) { _themes.AccentOverride = null; Apply(); return; }
        if (Color.TryParse(v.StartsWith('#') ? v : "#" + v, out var c)) { _themes.AccentOverride = c; Apply(); }
    }

    public void SelectSwatch(Swatch swatch)
    {
        _themes.AccentOverride = swatch.Color;
        _loading = true;
        CustomAccent = swatch.Color.ToString();
        _loading = false;
        Apply();
    }

    void Apply()
    {
        if (Application.Current is { } app) _themes.Apply(app);
    }

    public void Save()
    {
        var s = AppSettings.From(_themes, _settings);
        s.DefaultTimeoutMs = int.TryParse(DefaultTimeoutMs, out var t) && t >= 0 ? t : 30000;
        s.ResponseBeside = ResponseBeside;
        s.Save(_paths);
        AppSettings.RaiseChanged(s);
    }
}

public sealed class SectionConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly SectionConverter Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && int.TryParse(parameter as string, out var p) && i == p;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
