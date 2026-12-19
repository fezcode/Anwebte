using Anwebte.App.Services;
using Anwebte.App.ViewModels;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;

namespace Anwebte.App.Tests;

/// <summary>Windows gets caption buttons on the right; macOS and Linux get traffic lights on the left.</summary>
[Collection("WindowChrome")]
public class WindowChromeTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() { WindowChrome.UseTrafficLights = !OperatingSystem.IsWindows(); _dir.Dispose(); }

    Views.MainWindow Open(bool lights)
    {
        WindowChrome.UseTrafficLights = lights;
        new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark }.Apply(Application.Current!);
        var root = _dir.File("ws" + lights);
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home" + lights)), new FakeProtector(), a => a());
        var w = new Views.MainWindow { DataContext = new MainWindowViewModel(s, new Theming.ThemeManager()), Width = 1180, Height = 700 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return w;
    }

    static Control Named(Window w, string name) => w.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Windows_CaptionButtons_OnTheRight()
    {
        var w = Open(lights: false);
        Assert.True(Named(w, "WindowButtons").IsEffectivelyVisible);
        Assert.False(Named(w, "TrafficLights").IsEffectivelyVisible);
        var close = w.GetVisualDescendants().OfType<Button>().Single(b => ToolTip.GetTip(b) as string == "Close" && b.IsEffectivelyVisible);
        Assert.Equal(46, close.Bounds.Width);
        Assert.Equal(w.Bounds.Width, close.TranslatePoint(new Point(close.Bounds.Width, 0), w)!.Value.X, 0.5);
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "chrome-windows.png"));
        w.Close();
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void MacAndLinux_TrafficLights_OnTheLeft()
    {
        var w = Open(lights: true);
        Assert.False(Named(w, "WindowButtons").IsEffectivelyVisible);
        var lights = Named(w, "TrafficLights");
        Assert.True(lights.IsEffectivelyVisible);
        Assert.True(lights.TranslatePoint(new Point(0, 0), w)!.Value.X < 30, "traffic lights sit at the top left");
        // The settings button stays on the right.
        Assert.True(Named(w, "SettingsButton").IsEffectivelyVisible);
        var buttons = lights.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(["Close", "Minimize", "Zoom"], buttons.Select(b => ToolTip.GetTip(b) as string));
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "chrome-mac.png"));
        buttons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(WindowState.Minimized, w.WindowState);
        buttons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(w.IsVisible);
    }
}
