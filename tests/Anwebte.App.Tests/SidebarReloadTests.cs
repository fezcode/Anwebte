using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Anwebte.App.Tests;

public class SidebarReloadTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Sidebar_KeepsOneRowPerCollection_AfterAReload()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var c = s.Store.CreateCollection("Users API");
        s.Store.CreateRequest(c, "Get user", new RequestSpec());
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        vm.SidebarVm.Rebuild();
        foreach (var n in vm.SidebarVm.Collections) n.IsExpanded = true;
        var w = new Views.MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        w.Show();
        vm.SidebarVm.ActivateRunner(c);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var tree = w.GetVisualDescendants().OfType<TreeView>().First();
        int Rows() => tree.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Text == "Users API" && t.IsEffectivelyVisible);
        Assert.Equal(1, Rows());
        // A file written in the workspace (a new flow) makes the watcher reload it and the sidebar rebuild.
        vm.OpenFlows();
        ((FlowsPageViewModel)vm.Editor!).NewFlow();
        for (var i = 0; i < 40; i++) { Thread.Sleep(50); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(1, Rows());
        w.OpenSettings();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, Rows());
        w.Close();
        s.Dispose();
    }
}
