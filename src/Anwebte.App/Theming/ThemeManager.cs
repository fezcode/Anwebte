using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Anwebte.App.Theming;

public enum AppearanceMode { System, Dark, Light }

/// <summary>Holds the theme choice and writes it into application resources as brushes named after the palette keys.</summary>
public sealed class ThemeManager : IDisposable
{
    static readonly Color DarkOnSignal = Color.Parse("#1A1A12");
    List<ThemeFile> _user = new();
    FileSystemWatcher? _watcher;
    Timer? _debounce;
    string? _userDir;
    Action<Action> _dispatch = a => Dispatcher.UIThread.Post(a);

    public IReadOnlyList<ThemeFile> Themes => ThemeFile.Builtins().Concat(_user).ToList();
    public string ThemeId { get; set; } = "olive";
    public ThemeFile Current => Themes.FirstOrDefault(t => t.Id == ThemeId) ?? ThemeFile.Olive;
    public AppearanceMode Mode { get; set; } = AppearanceMode.System;
    public Color? AccentOverride { get; set; }
    /// <summary>0 makes surfaces opaque; 1 keeps the theme's translucency (WHDM's values); 2 doubles it.</summary>
    public double Glass { get; set; } = 1;
    /// <summary>User theme files that failed to load, with the reason.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    public event Action? Changed;

    public bool IsDark(Application app) => Mode switch
    {
        AppearanceMode.Dark => true,
        AppearanceMode.Light => false,
        _ => app.PlatformSettings?.GetColorValues().ThemeVariant != PlatformThemeVariant.Light,
    };

    /// <summary>The palette that will be applied, with accent and glass taken into account.</summary>
    public IReadOnlyDictionary<string, Color> Resolve(bool dark)
    {
        var useHighContrast = Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;
        var theme = useHighContrast ? ThemeFile.Builtins().Single(t => t.Id == "high-contrast") : Current;
        var colors = new Dictionary<string, Color>((dark ? theme.Dark : theme.Light).Colors);
        if (AccentOverride is { } accent && !useHighContrast)
        {
            colors["SignalFill"] = accent;
            colors["SignalInk"] = accent;
            colors["OnSignal"] = ThemeFile.Contrast(DarkOnSignal, accent) >= ThemeFile.Contrast(Colors.White, accent) ? DarkOnSignal : Colors.White;
        }
        var glass = Math.Clamp(Glass, 0, 2);
        foreach (var key in ThemeFile.GlassKeys)
        {
            var c = colors[key];
            colors[key] = Color.FromArgb((byte)Math.Round(255 - (255 - c.A) * glass), c.R, c.G, c.B);
        }
        return colors;
    }

    public void Apply(Application app)
    {
        var dark = IsDark(app);
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var colors = Resolve(dark);
        foreach (var (key, color) in colors)
        {
            app.Resources[key] = new SolidColorBrush(color);
            app.Resources[key + "Color"] = color;
        }
        // Fluent's tree and list items read these keys; route them to the palette.
        var hover = new SolidColorBrush(colors["RowHover"]);
        var selected = new SolidColorBrush(colors["RowSelected"]);
        var ink = new SolidColorBrush(colors["PageInk"]);
        app.Resources["TreeViewItemBackground"] = Brushes.Transparent;
        app.Resources["TreeViewItemBackgroundPointerOver"] = hover;
        app.Resources["TreeViewItemBackgroundPressed"] = selected;
        app.Resources["TreeViewItemBackgroundSelected"] = selected;
        app.Resources["TreeViewItemBackgroundSelectedPointerOver"] = selected;
        app.Resources["TreeViewItemBackgroundSelectedPressed"] = selected;
        foreach (var k in new[] { "", "PointerOver", "Pressed", "Selected", "SelectedPointerOver", "SelectedPressed" })
        {
            app.Resources["TreeViewItemForeground" + k] = ink;
            app.Resources["TreeViewItemBorderBrush" + k] = Brushes.Transparent;
        }
        app.Resources["TreeViewItemMinHeight"] = 30d;
        // Menus (context menus and menu flyouts) as WHDM's WinUI menus: an opaque header-colored card, row hover, faint
        // shortcuts and chevrons, a hairline rule between groups.
        var card = new SolidColorBrush(ThemeFile.Composite(colors["HeaderFill"], ThemeFile.Composite(colors["ListFill"], dark ? Colors.Black : Colors.White)));
        var faint = new SolidColorBrush(colors["FaintInk"]);
        var rule = new SolidColorBrush(colors["Rule"]);
        app.Resources["MenuFlyoutPresenterBackground"] = card;
        app.Resources["MenuFlyoutPresenterBorderBrush"] = rule;
        app.Resources["MenuFlyoutItemBackground"] = Brushes.Transparent;
        app.Resources["MenuFlyoutItemBackgroundPointerOver"] = hover;
        app.Resources["MenuFlyoutItemBackgroundPressed"] = selected;
        app.Resources["MenuFlyoutItemBackgroundDisabled"] = Brushes.Transparent;
        app.Resources["MenuFlyoutSubItemBackgroundSubMenuOpened"] = hover;
        foreach (var k in new[] { "", "PointerOver", "Pressed" })
        {
            app.Resources["MenuFlyoutItemForeground" + k] = ink;
            app.Resources["MenuFlyoutItemKeyboardAcceleratorTextForeground" + k] = faint;
            app.Resources["MenuFlyoutSubItemChevron" + k] = faint;
        }
        app.Resources["MenuFlyoutItemForegroundDisabled"] = faint;
        app.Resources["MenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled"] = faint;
        app.Resources["MenuFlyoutSubItemChevronDisabled"] = faint;
        app.Resources["MenuFlyoutSeparatorBackground"] = rule;
        // Shown where the system has no Mica/acrylic: the list surface, opaque.
        var list = colors["ListFill"];
        app.Resources["WindowFallback"] = new SolidColorBrush(ThemeFile.Composite(list, dark ? Colors.Black : Colors.White));
        // Fluent controls (checkboxes, toggles, focus) follow the signal color.
        var signal = colors["SignalFill"];
        app.Resources["SystemAccentColor"] = signal;
        app.Resources["SystemAccentColorLight1"] = signal;
        app.Resources["SystemAccentColorLight2"] = signal;
        app.Resources["SystemAccentColorLight3"] = signal;
        app.Resources["SystemAccentColorDark1"] = signal;
        app.Resources["SystemAccentColorDark2"] = signal;
        app.Resources["SystemAccentColorDark3"] = signal;
    }

    /// <summary>Loads user themes from <paramref name="dir"/> and reloads them when files change.</summary>
    public void Watch(string dir, Action<Action>? dispatch = null)
    {
        if (dispatch is not null) _dispatch = dispatch;
        _userDir = dir;
        Directory.CreateDirectory(dir);
        LoadUserThemes();
        _watcher?.Dispose();
        _debounce ??= new Timer(_ => _dispatch(() => { LoadUserThemes(); Changed?.Invoke(); }), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(dir, "*.piml") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
        FileSystemEventHandler h = (_, _) => _debounce.Change(250, Timeout.Infinite);
        _watcher.Changed += h;
        _watcher.Created += h;
        _watcher.Deleted += h;
        _watcher.Renamed += (_, _) => _debounce.Change(250, Timeout.Infinite);
        _watcher.EnableRaisingEvents = true;
    }

    void LoadUserThemes()
    {
        if (_userDir is null || !Directory.Exists(_userDir)) return;
        var themes = new List<ThemeFile>();
        var problems = new List<string>();
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(_userDir, "*.piml").Order(StringComparer.OrdinalIgnoreCase).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var file in files)
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (ThemeFile.Builtins().Any(b => b.Id == id)) id = "user-" + id;
            try { themes.Add(ThemeFile.Parse(id, File.ReadAllText(file))); }
            catch (Exception e) when (e is ThemeException or IOException or UnauthorizedAccessException) { problems.Add($"{Path.GetFileName(file)}: {e.Message}"); }
        }
        _user = themes;
        Problems = problems;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}
