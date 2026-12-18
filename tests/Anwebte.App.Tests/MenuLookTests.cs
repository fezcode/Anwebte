using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;

namespace Anwebte.App.Tests;

/// <summary>Renders a context menu's items (WHDM's menu look) so the styling can be checked and measured.</summary>
public class MenuLookTests
{
    public static Window MenuWindow(Theming.AppearanceMode mode)
    {
        new Theming.ThemeManager { Mode = mode }.Apply(Application.Current!);
        var presenter = new MenuFlyoutPresenter
        {
            ItemsSource = new object[]
            {
                new MenuItem { Header = "Open" },
                new MenuItem { Header = "Run…" },
                new MenuItem { Header = "New request" },
                new Separator(),
                new MenuItem { Header = "Rename", InputGesture = new KeyGesture(Key.F2) },
                new MenuItem { Header = "Duplicate", InputGesture = new KeyGesture(Key.D, KeyModifiers.Control) },
                new MenuItem { Header = "Export", Items = { new MenuItem { Header = "Postman v2.1…" } } },
                new MenuItem { Header = "Disabled item", IsEnabled = false },
                new MenuItem { Header = "Delete", InputGesture = new KeyGesture(Key.Delete) },
            },
            Width = 240,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
        };
        // One row as the pointer leaves it: the hover shape shows in the picture.
        ((MenuItem)((object[])presenter.ItemsSource!)[1]).IsSelected = true;
        var w = new Window { Width = 300, Height = 360, Content = new Border { Padding = new Thickness(20), Child = presenter } };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return w;
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void ContextMenu_Render()
    {
        foreach (var mode in new[] { Theming.AppearanceMode.Dark, Theming.AppearanceMode.Light })
        {
            var w = MenuWindow(mode);
            w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, $"menu-{mode}.png"));
            w.Close();
        }
    }
}
