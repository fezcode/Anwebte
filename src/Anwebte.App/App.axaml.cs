using Anwebte.App.Theming;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Anwebte.App;

public partial class App : Application
{
    /// <summary>The app-wide theme choice.</summary>
    public static ThemeManager Themes { get; } = new();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Themes.Apply(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new Window { Title = "ANWEBTE" };
        base.OnFrameworkInitializationCompleted();
    }
}
