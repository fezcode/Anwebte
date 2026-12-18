using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Anwebte.App.Tests;

public class RunnerUiTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    (WorkspaceSession Session, MainWindowViewModel Vm, CollectionItem Collection) Setup(string url, string name = "ws")
    {
        var root = _dir.File(name);
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File(name + "-home")), new FakeProtector(), a => a());
        var c = s.Store.CreateCollection("Users API");
        var a = new RequestSpec { Url = url + "/echo?u={{user}}" };
        a.Scripts.Test = "pm.test('ok', () => pm.response.to.have.status(200));";
        s.Store.CreateRequest(c, "List users", a);
        var b = new RequestSpec { Url = url + "/echo" };
        b.Scripts.Test = "pm.test('never ok', () => pm.expect(1).to.equal(2));";
        s.Store.CreateRequest(c, "Broken", b);
        var vm = new MainWindowViewModel(s, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        return (s, vm, s.Workspace.Collections[0]);
    }

    [Fact]
    public async Task Runner_UI_RunsAndShowsResults()
    {
        await using var server = await LocalServer.StartAsync();
        var (s, vm, c) = Setup(server.Url);
        using var _ = s;
        vm.SidebarVm.ActivateRunner(c);
        var page = Assert.IsType<RunnerPageViewModel>(vm.Editor);
        Assert.Equal(["List users", "Broken"], page.Requests.Select(r => r.Name));
        page.MoveDown(page.Requests[0]);
        Assert.Equal(["Broken", "List users"], page.Requests.Select(r => r.Name));
        page.Requests[0].Include = false;
        page.Iterations = "2";
        await page.RunCommand.ExecuteAsync(null);
        Assert.Equal(2, page.Steps.Count);
        Assert.All(page.Steps, st => Assert.Equal("List users", st.Name));
        Assert.Contains("2 of 2 tests passed", page.Summary);
        Assert.True(page.Passed);
        await page.RecentLoaded;
        Assert.Single(page.RecentRuns);
        page.ShowRun(page.RecentRuns[0]);
        Assert.Equal(2, page.Steps.Count);
    }

    [Fact]
    public async Task Runner_UI_DataPreview()
    {
        await using var server = await LocalServer.StartAsync();
        var (s, vm, c) = Setup(server.Url, "ws2");
        using var _ = s;
        Directory.CreateDirectory(Path.Combine(s.Workspace.Root, "data"));
        File.WriteAllText(Path.Combine(s.Workspace.Root, "data", "users.csv"), "user\nada\ngrace\nlin\n");
        var page = new RunnerPageViewModel(s, c);
        page.DataPath = "users.csv";
        await page.DataLoaded;
        Assert.Null(page.DataError);
        Assert.Equal("3 rows · user", page.DataSummary);
        Assert.Equal(["ada", "grace", "lin"], page.DataPreview);
        Assert.Equal("3", page.Iterations);
        page.Requests[1].Include = false;
        await page.RunCommand.ExecuteAsync(null);
        Assert.Equal(3, page.Steps.Count);
        page.DataPath = "nope.csv";
        await page.DataLoaded;
        Assert.Contains("nope.csv", page.DataError);
    }

    [Fact]
    public async Task Runner_UI_Export()
    {
        await using var server = await LocalServer.StartAsync();
        var (s, _, c) = Setup(server.Url, "ws3");
        using var __ = s;
        var page = new RunnerPageViewModel(s, c);
        Assert.Null(await page.ExportTextAsync("json"));
        await page.RunCommand.ExecuteAsync(null);
        Assert.False(page.Passed);
        Assert.Contains("<testsuites", await page.ExportTextAsync("junit"));
        Assert.StartsWith("<!DOCTYPE html>", await page.ExportTextAsync("html"));
        Assert.Contains("\"testsFailed\": 1", await page.ExportTextAsync("json"));
    }

    [Fact]
    public async Task Runner_UI_ExportIsMasked_AndDataLoadsOffThread()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws5");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("ws5-home")), new FakeProtector(), a => a());
        var env = s.Store.CreateEnvironment("Dev");
        env.Variables.Add(new VariableDef("key", "", Secret: true));
        env.Variables.Add(new VariableDef("later", "", Secret: true));
        s.Store.SaveEnvironment(env);
        const string secret = "k+e=y/\"s3cret ä";
        s.Vault.Set(Core.State.SecretKeys.Env(env.Slug, "key"), secret);
        s.ActiveEnvironment = s.Workspace.Environments.Single();
        var spec = new RequestSpec { Url = server.Url + "/echo?key={{key}}" };
        spec.Scripts.Test = "pm.environment.set('later', 'runtime-' + 'only-value'); console.log(pm.environment.get('later'), pm.response.json().query);";
        var c = s.Store.CreateCollection("C");
        s.Store.CreateRequest(c, "R", spec);
        var page = new RunnerPageViewModel(s, s.Workspace.Collections[0]);
        await page.RunCommand.ExecuteAsync(null);
        foreach (var kind in new[] { "json", "junit", "html" })
        {
            var text = (await page.ExportTextAsync(kind))!;
            Assert.DoesNotContain(secret, text);
            Assert.DoesNotContain(Core.Http.RequestPreparer.Escape(secret), text);
            Assert.DoesNotContain("runtime-only-value", text);
        }

        Directory.CreateDirectory(Path.Combine(root, "data"));
        File.WriteAllText(Path.Combine(root, "data", "big.csv"), "user\n" + string.Concat(Enumerable.Repeat("someone,with,a,longer,row\n", 800_000)));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        page.DataPath = "big.csv";
        Assert.True(sw.ElapsedMilliseconds < 100, $"the setter blocked for {sw.ElapsedMilliseconds} ms");
        await page.DataLoaded;
        Assert.StartsWith("800,000 rows", page.DataSummary.Replace("800000", "800,000"));
    }

    [Fact]
    public async Task Benchmark_UI_Limits()
    {
        await using var server = await LocalServer.StartAsync();
        var (s, vm, c) = Setup(server.Url, "ws6");
        using var _ = s;
        var page = new BenchmarkPageViewModel(s, (RequestItem)c.Children[0], ((RequestItem)c.Children[0]).Spec);
        page.Count = "2000000000";
        await page.RunCommand.ExecuteAsync(null);
        Assert.Contains("1,000,000", page.Error);
        page.Count = "10";
        page.Concurrency = "100000";
        await page.RunCommand.ExecuteAsync(null);
        Assert.Contains("256", page.Error);
    }

    [AvaloniaFact]
    public async Task Runner_Render()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await LocalServer.StartAsync();
        var (_, vm, c) = Setup(server.Url, "ws4");
        vm.SidebarVm.ActivateRunner(c);
        var page = (RunnerPageViewModel)vm.Editor!;
        page.Iterations = "2";
        await page.RunCommand.ExecuteAsync(null);
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "runner-olive-dark.png"));
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "never ok");
        w.Close();
    }
}
