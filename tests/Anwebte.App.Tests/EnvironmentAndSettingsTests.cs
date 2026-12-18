using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Anwebte.App.Tests;

public class EnvironmentAndSettingsTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly WorkspaceSession _session;

    public EnvironmentAndSettingsTests()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        _session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
    }

    public void Dispose()
    {
        _session.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void SecretToggle_MovesValueToVault_FileHasNoValue()
    {
        var env = _session.Store.CreateEnvironment("Local");
        var vm = new EnvironmentEditorViewModel(_session, env);
        vm.Rows.Last().Key = "token";
        vm.Rows.First(r => r.Key == "token").Initial = "s3cret";
        vm.Rows.First(r => r.Key == "token").Secret = true;
        Assert.True(vm.IsDirty);
        vm.Save();
        Assert.False(vm.IsDirty);
        Assert.DoesNotContain("s3cret", File.ReadAllText(_session.Store.FileOf(env)));
        Assert.Equal("s3cret", _session.Vault.Get("env/local/token"));
        var again = new EnvironmentEditorViewModel(_session, _session.Workspace.Environments.Single());
        Assert.Equal("s3cret", again.Rows[0].Initial);
        Assert.True(again.Rows[0].Secret);
    }

    [Fact]
    public void CurrentValue_StoredInLocalStateOnly()
    {
        var env = _session.Store.CreateEnvironment("Local");
        env.Variables.Add(new VariableDef("base", "http://initial"));
        _session.Store.SaveEnvironment(env);
        var vm = new EnvironmentEditorViewModel(_session, env);
        vm.Rows[0].Current = "http://mine";
        Assert.False(vm.IsDirty);
        Assert.Equal("http://mine", _session.State.Current[VariableScopes.EnvStateId("local")]["base"]);
        Assert.DoesNotContain("mine", File.ReadAllText(_session.Store.FileOf(env)));
        vm.ResetCurrentToInitial();
        Assert.Equal("", vm.Rows[0].Current);
        Assert.False(_session.State.Current.TryGetValue(VariableScopes.EnvStateId("local"), out var c) && c.ContainsKey("base"));
    }

    [Fact]
    public void Globals_EditAndSave()
    {
        var vm = new EnvironmentEditorViewModel(_session, null);
        Assert.Equal("Globals", vm.Title);
        vm.Rows.Last().Key = "g";
        vm.Rows.First(r => r.Key == "g").Initial = "1";
        vm.Save();
        Assert.Equal([new VariableDef("g", "1")], WorkspaceStore.Open(_session.Workspace.Root).Globals);
    }

    [Fact]
    public void RenameEnvironment_KeepsSlug()
    {
        var env = _session.Store.CreateEnvironment("Local");
        var vm = new EnvironmentEditorViewModel(_session, env) { Name = "Local dev" };
        vm.Save();
        Assert.Equal("Local dev", WorkspaceStore.Open(_session.Workspace.Root).Environments.Single(e => e.Slug == "local").Name);
    }

    [Fact]
    public void StatusBar_EnvironmentSwitch_UpdatesSession()
    {
        _session.Store.CreateEnvironment("Local");
        _session.Store.CreateEnvironment("Prod");
        var vm = new MainWindowViewModel(_session, new ThemeManager());
        Assert.Equal("No environment", vm.ActiveEnvironmentName);
        Assert.Equal(["No environment", "Local", "Prod"], vm.EnvironmentChoices.Select(c => c.Name));
        vm.SelectEnvironment(vm.EnvironmentChoices[2]);
        Assert.Equal("prod", _session.ActiveEnvironment!.Slug);
        Assert.Equal("Prod", vm.ActiveEnvironmentName);
        Assert.True(vm.SidebarVm.Environments.Single(e => e.Name == "Prod").IsActive);
        vm.SelectEnvironment(vm.EnvironmentChoices[0]);
        Assert.Null(_session.ActiveEnvironment);
    }

    [Fact]
    public void OpenEnvironment_ShowsEditorPage()
    {
        var env = _session.Store.CreateEnvironment("Local");
        var vm = new MainWindowViewModel(_session, new ThemeManager());
        vm.SidebarVm.Rebuild();
        vm.SidebarVm.ActivateEnvironment(vm.SidebarVm.Environments[0]);
        var page = Assert.IsType<EnvironmentEditorViewModel>(vm.Editor);
        Assert.Equal("Local", page.Name);
    }

    [AvaloniaFact]
    public void Settings_ThemeChangeAppliesLive()
    {
        using var dir = new TempDir();
        var themes = new ThemeManager { Mode = AppearanceMode.Dark };
        var settings = new SettingsViewModel(themes, new AppPaths(dir.Path));
        settings.SelectedTheme = settings.Themes.Single(t => t.Id == "mist");
        Assert.Equal(Color.Parse("#5B9BF0"), ((SolidColorBrush)Application.Current!.Resources["SignalFill"]!).Color);
        settings.SelectSwatch(settings.Swatches[2]);
        Assert.Equal(settings.Swatches[2].Color, ((SolidColorBrush)Application.Current.Resources["SignalFill"]!).Color);
        settings.GlassPercent = 0;
        Assert.Equal(255, ((SolidColorBrush)Application.Current.Resources["ListFill"]!).Color.A);
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Application.Current);
    }

    [AvaloniaFact]
    public void Settings_PersistAcrossRestart()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var s1 = new SettingsViewModel(new ThemeManager(), paths)
        {
            SelectedTheme = ThemeFile.Builtins().Single(t => t.Id == "slate"),
            SelectedMode = AppearanceMode.Light,
            GlassPercent = 45,
            DefaultTimeoutMs = "12000",
            ResponseBeside = true,
        };
        s1.SelectSwatch(s1.Swatches[4]);
        s1.Save();
        var themes = new ThemeManager();
        var loaded = AppSettings.Load(paths);
        loaded.ApplyTo(themes);
        Assert.Equal("slate", themes.ThemeId);
        Assert.Equal(AppearanceMode.Light, themes.Mode);
        Assert.Equal(1.5, themes.Glass, 3);
        Assert.Equal(s1.Swatches[4].Color, themes.AccentOverride);
        Assert.Equal(12000, loaded.DefaultTimeoutMs);
        Assert.True(loaded.ResponseBeside);
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Application.Current!);
    }
}
