using System.Reflection;
using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.Core.Http;
using Anwebte.Core.State;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Anwebte.App;

public partial class App : Application
{
    /// <summary>The app-wide theme choice.</summary>
    public static ThemeManager Themes { get; } = new();

    public static WindowManager? Manager { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Themes.Apply(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Last line of defence: an unexpected error is shown in the window it happened in, never a crash
            // that throws away unsaved tabs.
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                var window = desktop.Windows.OfType<Views.MainWindow>().FirstOrDefault(w => w.IsActive) ?? desktop.Windows.OfType<Views.MainWindow>().FirstOrDefault();
                if (window?.DataContext is MainWindowViewModel vm) vm.ErrorText = $"Something went wrong: {e.Exception.Message}";
            };
            var paths = AppPaths.FromEnvironment();
            var settings = AppSettings.Load(paths);
            AppSettings.Current = settings;
            settings.ApplyTo(Themes);
            Themes.Watch(paths.Themes);
            Themes.Changed += () => Themes.Apply(this);
            Themes.Apply(this);
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            RequestPreparer.UserAgent = $"ANWEBTE/{version?.ToString(3) ?? "0.1.0"}";
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            Manager = new WindowManager(paths, new DpapiProtector(), Themes);
            Manager.Start(desktop.Args ?? []);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
