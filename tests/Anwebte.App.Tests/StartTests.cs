using Avalonia.Headless;
using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.App.Views;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia.Headless.XUnit;

namespace Anwebte.App.Tests;

public class StartTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly AppPaths _paths;

    public StartTests() => _paths = new AppPaths(_dir.File("home"));

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void CreateWorkspace_WritesSample()
    {
        var root = _dir.File("apis");
        WorkspaceFactory.CreateWithSample(root, "My APIs", new FakeProtector(), _paths);
        var ws = WorkspaceStore.Open(root);
        Assert.Equal("My APIs", ws.Name);
        var req = Assert.Single(ws.AllRequests());
        Assert.Equal("{{base}}/get", req.Spec.Url);
        Assert.Equal("Getting started", ws.Collections[0].Name);
        var env = Assert.Single(ws.Environments);
        Assert.Equal(new VariableDef("base", "https://httpbin.org"), env.Variables[0]);
        Assert.Equal("sample", LocalState.Load(_paths.WorkspaceState(ws.Id)).Environment);
    }

    [Fact]
    public void Recent_OrderedAndCapped()
    {
        var recent = new RecentStore(_paths);
        for (var i = 0; i < 25; i++) recent.Touch($"C:\\ws{i}", $"W{i}", DateTimeOffset.UnixEpoch.AddDays(i));
        recent.Touch("C:\\ws3", "W3", DateTimeOffset.UnixEpoch.AddDays(100));
        var again = new RecentStore(_paths);
        Assert.Equal(20, again.Items.Count);
        Assert.Equal("W3", again.Items[0].Name);
        Assert.Equal("W24", again.Items[1].Name);
        again.Forget("C:\\ws3");
        Assert.DoesNotContain(new RecentStore(_paths).Items, r => r.Name == "W3");
    }

    [Fact]
    public void Recent_TracksOpenWindows()
    {
        var recent = new RecentStore(_paths);
        recent.SetOpen("C:\\a", true);
        recent.SetOpen("C:\\b", true);
        recent.SetOpen("C:\\a", false);
        Assert.Equal(["C:\\b"], new RecentStore(_paths).Open);
    }

    [Fact]
    public void MissingSecrets_FillsVault()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        File.WriteAllText(Path.Combine(root, "environments", "prod.env.piml"),
            "(anwebte) 1\n(name) Prod\n(variables)\n  > (item)\n    (key) token\n    (secret) true\n");
        using var session = WorkspaceSession.Open(root, _paths, new FakeProtector(), a => a());
        var vm = new MissingSecretsViewModel(session);
        var row = Assert.Single(vm.Rows);
        Assert.Equal("Prod: token", row.Label);
        row.Value = "t0k";
        vm.Save();
        Assert.Equal("t0k", session.Vault.Get("env/prod/token"));
        Assert.Empty(session.MissingSecrets());
    }

    [AvaloniaFact]
    public void OpenSameWorkspaceTwice_FocusesExisting()
    {
        var root = _dir.File("ws2");
        WorkspaceStore.Create(root, "W");
        var manager = new WindowManager(_paths, new FakeProtector(), new ThemeManager());
        var w1 = manager.OpenWorkspace(root);
        var w2 = manager.OpenWorkspace(root);
        Assert.Same(w1, w2);
        Assert.Single(manager.Windows);
        Assert.Equal([Path.GetFullPath(root)], new RecentStore(_paths).Open);
        Assert.Equal("W", new RecentStore(_paths).Items[0].Name);
        w1!.Close();
    }

    [AvaloniaFact]
    public void OpenNonWorkspace_ReturnsNull()
    {
        var manager = new WindowManager(_paths, new FakeProtector(), new ThemeManager());
        Assert.Null(manager.OpenWorkspace(_dir.File("not-a-workspace")));
    }
}

public class StartFlowRenderTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [AvaloniaFact]
    public void Start_NoArgs_ShowsStartWindow_AndSnapshot()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        var paths = new AppPaths(_dir.File("home"));
        new RecentStore(paths).Touch(@"C:\Users\Public\Documents\billing-api", "Billing API");
        new RecentStore(paths).Touch(@"C:\Users\Public\Documents\users-api", "Users API");
        var manager = new WindowManager(paths, new FakeProtector(), new ThemeManager());
        manager.Start([]);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(manager.Windows);
        var found = manager.StartWindow;
        Assert.NotNull(found);
        found!.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "start-olive-dark.png"));
        found.Close();
    }

    [AvaloniaFact]
    public void Start_WithFolderArg_OpensIt_AndReopensNextTime()
    {
        var paths = new AppPaths(_dir.File("home"));
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var m1 = new WindowManager(paths, new FakeProtector(), new ThemeManager());
        m1.Start([root]);
        var w = Assert.Single(m1.Windows);
        w.Close();
        var m2 = new WindowManager(paths, new FakeProtector(), new ThemeManager());
        m2.Start([]);
        Assert.Single(m2.Windows);
        m2.Windows.Single().Close();
    }
}

