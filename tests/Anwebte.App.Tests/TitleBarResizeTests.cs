using Anwebte.App.ViewModels;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Anwebte.App.Tests;

public class TitleBarResizeTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void CaptionButtons_StayInsideTheWindow_AtAnyWidth()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        s.Store.CreateEnvironment("A rather long environment name");
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        var w = new Views.MainWindow { DataContext = vm, Width = 1180, Height = 760 };
        w.Show();
        // The smallest window there is, then with the sidebar dragged wide.
        foreach (var (width, sidebar) in new[] { (1180d, 208d), (w.MinWidth, 208d), (w.MinWidth, 480d) })
        {
            w.Width = width;
            var grid = w.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "Root");
            grid.ColumnDefinitions[0].Width = new GridLength(sidebar);
            // The title bar fits its middle after a size change: let both layout passes finish.
            for (var i = 0; i < 3; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); }
            foreach (var tip in new[] { "Settings (Ctrl+,)", "Minimize", "Maximize", "Close" })
            {
                var b = w.GetVisualDescendants().OfType<Button>().Single(x => ToolTip.GetTip(x) as string == tip && x.IsEffectivelyVisible);
                var at = b.TranslatePoint(new Point(0, 0), w)!.Value;
                Assert.True(at.X >= 0 && at.X + b.Bounds.Width <= w.Bounds.Width + 0.5 && b.IsEffectivelyVisible,
                    $"{tip} at {at.X:0}..{at.X + b.Bounds.Width:0} in a {w.Bounds.Width:0} px window (sidebar {sidebar})");
            }
            // The picker and the search box never cover each other or the window buttons.
            var picker = w.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "EnvPicker");
            var search = w.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SearchBox");
            var settings = w.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "SettingsButton");
            var searchRight = search.TranslatePoint(new Point(search.Bounds.Width, 0), w)!.Value.X;
            Assert.True(searchRight <= settings.TranslatePoint(new Point(0, 0), w)!.Value.X + 0.5, $"search overlaps the buttons at {width}/{sidebar}: search right {searchRight:0}, settings {settings.TranslatePoint(new Point(0, 0), w)!.Value.X:0}, picker {picker.Bounds.Width:0}, search {search.Bounds.Width:0}, center {w.GetVisualDescendants().OfType<Panel>().Single(x => x.Name == "TitleCenter").Bounds} toolbar {w.GetVisualDescendants().OfType<StackPanel>().Single(x => x.Name == "Toolbar").Bounds} caps {w.GetVisualDescendants().OfType<StackPanel>().Single(x => x.Name == "CaptionButtons").Bounds} dock {w.GetVisualDescendants().OfType<DockPanel>().First().Bounds}");
            Assert.True(picker.Bounds.Width >= 40 && search.Bounds.Width >= 80, $"picker {picker.Bounds.Width:0}, search {search.Bounds.Width:0} at {width}/{sidebar}");
        }
        w.Close();
        s.Dispose();
    }
}
