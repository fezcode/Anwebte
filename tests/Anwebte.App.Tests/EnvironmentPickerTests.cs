using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Anwebte.App.Tests;

public class EnvironmentPickerTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void TitleBar_EnvironmentPicker_SetsTheActiveEnvironment()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var local = s.Store.CreateEnvironment("Local");
        s.Store.CreateEnvironment("Staging");
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // The picker sits in the title bar, where Postman has it, showing the active environment.
        var picker = w.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "EnvPicker");
        Assert.True(picker.IsEffectivelyVisible);
        Assert.Equal(["No environment", "Local", "Staging"], picker.Items.Cast<MainWindowViewModel.EnvironmentChoice>().Select(c => c.Name));
        Assert.Equal("No environment", ((MainWindowViewModel.EnvironmentChoice)picker.SelectedItem!).Name);

        picker.SelectedIndex = 1;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("Local", s.ActiveEnvironment?.Name);
        Assert.Equal("Local", vm.ActiveEnvironmentName);

        // Choosing from the status bar menu (or anywhere else) moves the picker too.
        vm.SelectEnvironment(vm.EnvironmentChoices.Single(c => c.Name == "Staging"));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("Staging", ((MainWindowViewModel.EnvironmentChoice)picker.SelectedItem!).Name);

        // A new environment shows up in the picker straight away.
        vm.NewEnvironment();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, picker.Items.Count);
        w.Close();
        s.Dispose();
    }
}

public class EnvironmentPickerRestoreTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Picker_ShowsAnEnvironmentThatWasActiveBeforeTheWindowOpened()
    {
        // As at startup: the session restores the last environment before the window exists.
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        // The real dispatcher, as the app has it: the watcher's reload of the saved environment arrives later.
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var local = s.Store.CreateEnvironment("Local");
        local.Variables.Add(new VariableDef("base", "https://api.example.com"));
        s.Store.SaveEnvironment(local);
        s.ActiveEnvironment = local;
        s.Store.CreateEnvironment("Staging");
        var c = s.Store.CreateCollection("Users API");
        var get = s.Store.CreateRequest(c, "Get user", new RequestSpec { Url = "{{base}}/users/1" });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        vm.SidebarVm.Rebuild();
        // Tabs restored with the window, as at startup.
        var tab = vm.Open(get);
        vm.ActiveTab = tab;
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        // The first frame, as the user first sees the window.
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var picker = w.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "EnvPicker");
        Assert.Equal("Local", (picker.SelectedItem as MainWindowViewModel.EnvironmentChoice)?.Name);
        Assert.Equal("Local", s.ActiveEnvironment?.Name);
        w.Close();
        s.Dispose();
    }
}

public class ToolbarActionTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task TitleBar_IconActions_SendRunAndOpen()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var c = s.Store.CreateCollection("Echo");
        var r = s.Store.CreateRequest(c, "Ping", new RequestSpec { Url = server.Url + "/echo" });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        var opened = new List<string>();
        vm.OpenPath = opened.Add;
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // WHDM's row of icons beside the main button: send, stop, run, a rule, the folder and More.
        var names = w.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Name).ToHashSet();
        Assert.Superset(new HashSet<string?> { "SendButton", "StopButton", "RunButton", "FolderButton", "MoreButton" }, names);
        Assert.False(vm.HasActiveTab);

        var tab = vm.Open(r);
        Assert.True(vm.HasActiveTab);
        await vm.SendActiveAsync();
        Assert.Equal(200, tab.Response?.Result.Status);

        vm.RunActiveCollection();
        var runner = Assert.IsType<RunnerPageViewModel>(vm.Editor);

        vm.OpenWorkspaceFolder();
        Assert.Equal([s.Workspace.Root], opened);
        w.Close();
        s.Dispose();
    }
}
