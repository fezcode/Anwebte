using Anwebte.App.Theming;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Anwebte.App.Tests;

public class ThemeTests
{
    static readonly Dictionary<string, string> WhdmDark = new()
    {
        ["ChromeFill"] = "#EB1E221B", ["ListFill"] = "#F523271F", ["HeaderFill"] = "#F5262B22", ["RowHover"] = "#2CE9EBE1",
        ["RowSelected"] = "#40E9EBE1", ["Rule"] = "#343A2D", ["TrackFill"] = "#3A4032", ["PageInk"] = "#E9EBE1",
        ["MutedInk"] = "#A1A694", ["FaintInk"] = "#737866", ["SignalFill"] = "#F2C230", ["SignalInk"] = "#F2C230",
        ["OnSignal"] = "#1A1A12", ["FieldFill"] = "#1A1D17",
    };

    static readonly Dictionary<string, string> WhdmLight = new()
    {
        ["ChromeFill"] = "#F0E7E8DD", ["ListFill"] = "#FAF6F6F0", ["HeaderFill"] = "#FAEEEFE6", ["RowHover"] = "#1420241B",
        ["RowSelected"] = "#2620241B", ["Rule"] = "#D4D6C8", ["TrackFill"] = "#D6D9C9", ["PageInk"] = "#20241B",
        ["MutedInk"] = "#5C6252", ["FaintInk"] = "#8C9180", ["SignalFill"] = "#E2A900", ["SignalInk"] = "#8A6800",
        ["OnSignal"] = "#1A1A12", ["FieldFill"] = "#FFFFFF",
    };

    [Fact]
    public void Olive_MatchesWhdmPaletteExactly()
    {
        var olive = ThemeFile.Builtins().Single(t => t.Id == "olive");
        foreach (var (key, hex) in WhdmDark) Assert.Equal(Color.Parse(hex), olive.Dark.Colors[key]);
        foreach (var (key, hex) in WhdmLight) Assert.Equal(Color.Parse(hex), olive.Light.Colors[key]);
    }

    [Fact]
    public void BuiltinThemes_AllParseAndPassContrast()
    {
        var themes = ThemeFile.Builtins();
        Assert.Equal(["olive", "mist", "slate", "sand", "high-contrast"], themes.Select(t => t.Id));
        foreach (var t in themes)
        {
            foreach (var (palette, backdrop) in new[] { (t.Dark, Colors.Black), (t.Light, Colors.White) })
            {
                Assert.Equal(ThemeFile.Keys.Count, palette.Colors.Count);
                var list = ThemeFile.Composite(palette.Colors["ListFill"], backdrop);
                Assert.True(ThemeFile.Contrast(palette.Colors["PageInk"], list) >= 4.5, $"{t.Id} PageInk");
                Assert.True(ThemeFile.Contrast(palette.Colors["MutedInk"], list) >= 3, $"{t.Id} MutedInk");
                Assert.True(ThemeFile.Contrast(palette.Colors["OnSignal"], palette.Colors["SignalFill"]) >= 4.5, $"{t.Id} OnSignal");
            }
        }
    }

    [Fact]
    public void Parse_MissingKeyFallsBackToOlive()
    {
        var t = ThemeFile.Parse("mine", "(anwebte_theme) 1\n(name) Mine\n(dark)\n  (signal_fill) \"#FF0000\"\n");
        Assert.Equal("Mine", t.Name);
        Assert.Equal(Color.Parse("#FF0000"), t.Dark.Colors["SignalFill"]);
        Assert.Equal(Color.Parse("#E9EBE1"), t.Dark.Colors["PageInk"]);
        Assert.Equal(Color.Parse("#20241B"), t.Light.Colors["PageInk"]);
    }

    [Fact]
    public void Parse_AcceptsUnquotedHexWithoutHash()
    {
        var t = ThemeFile.Parse("mine", "(anwebte_theme) 1\n(name) Mine\n(dark)\n  (signal_fill) FF0000\n  (rule) 000000\n");
        Assert.Equal(Color.Parse("#FF0000"), t.Dark.Colors["SignalFill"]);
        Assert.Equal(Color.Parse("#000000"), t.Dark.Colors["Rule"]);
    }

    [Fact]
    public void Parse_BadColor_ReportsKey()
    {
        var e = Assert.Throws<ThemeException>(() => ThemeFile.Parse("bad", "(name) Bad\n(dark)\n  (page_ink) \"#XYZ\"\n"));
        Assert.Contains("page_ink", e.Message);
    }

    [AvaloniaFact]
    public void Apply_SetsDynamicResources()
    {
        var m = new ThemeManager { Mode = AppearanceMode.Dark };
        m.Apply(Application.Current!);
        Assert.Equal(Color.Parse("#F2C230"), ((SolidColorBrush)Application.Current!.Resources["SignalFill"]!).Color);
        Assert.Equal(Color.Parse("#9FCF86"), ((SolidColorBrush)Application.Current.Resources["MethodGet"]!).Color);
        m.Mode = AppearanceMode.Light;
        m.Apply(Application.Current);
        Assert.Equal(Color.Parse("#E2A900"), ((SolidColorBrush)Application.Current.Resources["SignalFill"]!).Color);
    }

    [AvaloniaFact]
    public void AccentOverride_ChangesSignalAndOnSignal()
    {
        var m = new ThemeManager { Mode = AppearanceMode.Dark, AccentOverride = Color.Parse("#1E3A8A") };
        m.Apply(Application.Current!);
        Assert.Equal(Color.Parse("#1E3A8A"), ((SolidColorBrush)Application.Current!.Resources["SignalFill"]!).Color);
        Assert.Equal(Colors.White, ((SolidColorBrush)Application.Current.Resources["OnSignal"]!).Color);
        m.AccentOverride = Color.Parse("#F2C230");
        m.Apply(Application.Current);
        Assert.Equal(Color.Parse("#1A1A12"), ((SolidColorBrush)Application.Current.Resources["OnSignal"]!).Color);
    }

    [AvaloniaFact]
    public void Glass_ZeroMakesSurfacesOpaque()
    {
        var m = new ThemeManager { Mode = AppearanceMode.Dark, Glass = 0 };
        m.Apply(Application.Current!);
        Assert.Equal(255, ((SolidColorBrush)Application.Current!.Resources["ListFill"]!).Color.A);
        m.Glass = 1;
        m.Apply(Application.Current);
        Assert.Equal(0xF5, ((SolidColorBrush)Application.Current.Resources["ListFill"]!).Color.A);
    }

    [AvaloniaFact]
    public void UserThemeFile_LiveReloads()
    {
        using var dir = new TempDir();
        using var m = new ThemeManager();
        var fired = new ManualResetEventSlim();
        m.Changed += () => fired.Set();
        m.Watch(dir.Path, a => a());
        File.WriteAllText(Path.Combine(dir.Path, "neon.piml"), "(anwebte_theme) 1\n(name) Neon\n(dark)\n  (signal_fill) \"#00FF88\"\n");
        Assert.True(fired.Wait(3000));
        Assert.Contains(m.Themes, t => t.Id == "neon" && t.Name == "Neon");
    }
}
