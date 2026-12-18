using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Anwebte.App.Tests;

public class EnvironmentUxTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    WorkspaceSession Open()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var local = s.Store.CreateEnvironment("Local");
        local.Variables.Add(new VariableDef("base", "http://127.0.0.1:9"));
        s.Store.SaveEnvironment(local);
        s.Store.CreateEnvironment("Staging");
        return s;
    }

    [Fact]
    public void Request_MissingVariable_OffersTheEnvironmentsThatHaveIt()
    {
        using var s = Open();
        var c = s.Store.CreateCollection("C");
        var spec = new RequestSpec { Url = "{{base}}/users" };
        spec.Headers.Add(new KeyValueRow("X-Trace", "{{trace}}", Enabled: false));
        var r = s.Store.CreateRequest(c, "Users", spec);
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        var tab = vm.Open(r);

        // A disabled header's variable does not count; base has no value until an environment gives it one.
        Assert.Equal(["base"], tab.MissingVariables);
        Assert.Contains("{{base}}", tab.MissingHint);
        var offer = Assert.Single(tab.HintEnvironments);
        Assert.Equal("Local", offer.Name);

        tab.UseEnvironment(offer);
        Assert.Equal("Local", s.ActiveEnvironment?.Name);
        Assert.Empty(tab.MissingVariables);
        Assert.False(tab.HasMissingVariables);

        // Switching away brings the hint back; typing a variable nobody defines offers nothing.
        vm.SelectEnvironment(vm.EnvironmentChoices[0]);
        Assert.True(tab.HasMissingVariables);
        tab.Url = "{{nowhere}}/x";
        Assert.Equal(["nowhere"], tab.MissingVariables);
        Assert.Empty(tab.HintEnvironments);
    }

    [Fact]
    public void EnvironmentEditor_And_Sidebar_SetTheActiveEnvironment()
    {
        using var s = Open();
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        var editor = vm.OpenEnvironment(s.Workspace.Environments.Single(e => e.Name == "Local"));
        Assert.False(editor.IsActive);
        editor.MakeActive();
        Assert.True(editor.IsActive);
        Assert.Equal("Local", vm.ActiveChoice?.Name);

        vm.SidebarVm.UseEnvironment(vm.SidebarVm.Environments.Single(e => e.Name == "Staging"));
        Assert.Equal("Staging", s.ActiveEnvironment?.Name);
        Assert.True(vm.SidebarVm.Environments.Single(e => e.Name == "Staging").IsActive);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void StatusBar_HasNoSecondEnvironmentPicker()
    {
        using var s = Open();
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        var w = new Views.MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(w.GetVisualDescendants().OfType<Button>(), b => b.Name == "EnvButton" && b.IsEffectivelyVisible);
        Assert.Single(w.GetVisualDescendants().OfType<ComboBox>(), c => c.Name == "EnvPicker");
        w.Close();
    }
}
