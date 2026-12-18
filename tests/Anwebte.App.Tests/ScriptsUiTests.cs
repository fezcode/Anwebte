using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Anwebte.App.Tests;

public class ScriptsUiTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    WorkspaceSession Open(string name = "ws")
    {
        var root = _dir.File(name);
        WorkspaceStore.Create(root, "W");
        return WorkspaceSession.Open(root, new AppPaths(_dir.File(name + "-home")), new FakeProtector(), a => a());
    }

    [Fact]
    public void Snippets_InsertIntoScripts()
    {
        using var s = Open();
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", new RequestSpec { Url = "https://x.example" });
        var tab = new RequestTabViewModel(s, r) { TestScript = "// mine" };
        var status = RequestTabViewModel.Snippets.First(x => x.Name == "Status code is 200");
        tab.InsertSnippet(status, pre: false);
        Assert.StartsWith("// mine\n\npm.test(\"Status code is 200\"", tab.TestScript);
        tab.InsertSnippet(RequestTabViewModel.Snippets.First(x => x.Name == "Set an environment variable"), pre: true);
        Assert.Contains("pm.environment.set(", tab.PreScript);
        Assert.True(tab.IsDirty);
        Assert.True(RequestTabViewModel.Snippets.Count >= 10);
    }

    [Fact]
    public async Task TestsTab_ShowsResults()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = Open();
        var spec = new RequestSpec { Url = server.Url + "/echo" };
        spec.Scripts.Test = "pm.test('ok', () => pm.response.to.have.status(200)); pm.test('bad', () => pm.expect(1).to.equal(2));";
        spec.Assertions.Add(new Assertion(AssertionSource.JsonPath, "$.method", AssertionOp.Equals, "GET"));
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", spec);
        var tab = new RequestTabViewModel(s, r);
        await tab.SendCommand.ExecuteAsync(null);
        var resp = tab.Response!;
        Assert.Equal(["ok", "bad", "$.method equals GET"], resp.Tests.Select(t => t.Name));
        Assert.Equal("Tests 2/3", resp.TestsHeader);
        Assert.Contains("expected 1 to equal 2", resp.Tests[1].Error);
        Assert.Equal("assertion", resp.Tests[2].Source);
    }

    [Fact]
    public async Task Console_GroupsBySend()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = Open();
        var vm = new MainWindowViewModel(s, new ThemeManager());
        var spec = new RequestSpec { Url = server.Url + "/echo" };
        spec.Scripts.Pre = "console.log('pre says hi'); console.warn('careful');";
        spec.Scripts.Test = "console.error('test says', pm.response.code);";
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", spec);
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(r);
        await tab.SendCommand.ExecuteAsync(null);
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Console.Groups.Count);
        var g = vm.Console.Groups[^1];
        Assert.Contains("GET", g.Title);
        Assert.Contains("200", g.Title);
        Assert.Equal(["pre says hi", "careful", "test says 200"], g.Entries.Select(e => e.Text));
        Assert.Contains("GET " + server.Url + "/echo", g.RawRequest);
        Assert.Contains("200", g.RawResponse);
        vm.Console.ShowWarn = false;
        Assert.DoesNotContain(vm.Console.Groups[^1].VisibleEntries, e => e.Level == "warn");
        Assert.Equal(2, vm.Console.ErrorCount);
        vm.Console.Clear();
        Assert.Empty(vm.Console.Groups);
        Assert.Equal(0, vm.Console.ErrorCount);
    }

    [Fact]
    public void Checks_EditAndSave()
    {
        using var s = Open();
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", new RequestSpec { Url = "https://x.example" });
        var tab = new RequestTabViewModel(s, r);
        var a = tab.Checks.AddAssertion();
        a.Source = AssertionSource.JsonPath;
        a.Property = "$.id";
        a.Op = AssertionOp.Exists;
        var c = tab.Checks.AddCapture();
        c.Expression = "$.token";
        c.Variable = "token";
        c.Scope = VariableScope.Collection;
        Assert.True(tab.IsDirty);
        Assert.True(tab.Save());
        var back = WorkspaceStore.Open(s.Workspace.Root).Collections[0].Children.OfType<RequestItem>().Single().Spec;
        Assert.Equal(new Assertion(AssertionSource.JsonPath, "$.id", AssertionOp.Exists, ""), Assert.Single(back.Assertions));
        Assert.Equal(new Capture(CaptureSource.JsonPath, "$.token", "token", VariableScope.Collection), Assert.Single(back.Captures));
        tab.Checks.Remove(tab.Checks.Assertions[0]);
        Assert.Empty(tab.ToSpec().Assertions);
        Assert.Equal(1, tab.ChecksCount);
    }

    [Fact]
    public async Task Trace_PopupShowsSource()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = Open();
        var env = s.Store.CreateEnvironment("Dev");
        env.Variables.Add(new VariableDef("token", "", Secret: true));
        env.Variables.Add(new VariableDef("user", "ada"));
        s.Store.SaveEnvironment(env);
        s.ActiveEnvironment = s.Workspace.Environments.Single();
        var spec = new RequestSpec { Url = server.Url + "/echo?u={{user}}" };
        spec.Headers.Add(new KeyValueRow("X-Test", "{{token}}"));
        spec.Scripts.Pre = "// get a token\npm.environment.set('token', 'tok' + '123');";
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", spec);
        var tab = new RequestTabViewModel(s, r);
        Assert.Equal("user = ada · Environment", tab.DescribeVariable("user"));
        await tab.SendCommand.ExecuteAsync(null);
        var token = tab.DescribeVariable("token")!;
        Assert.Contains("token = •••• · Environment", token);
        Assert.Contains("set by Request R / pre-request, line 2", token);
        Assert.Contains("used in header X-Test", token);
        Assert.DoesNotContain("tok123", token);
        Assert.Contains("used in url", tab.DescribeVariable("user"));
        Assert.Equal("nope is not defined", tab.DescribeVariable("nope"));
    }

    [Theory]
    [InlineData("{{base}}/users/{{id}}", 3, "base")]
    [InlineData("{{base}}/users/{{id}}", 17, "id")]
    [InlineData("{{base}}/users/{{id}}", 12, null)]
    [InlineData("{{ spaced }}", 5, "spaced")]
    [InlineData("{{open", 3, null)]
    public void Hover_FindsVariableAtOffset(string text, int offset, string? name) => Assert.Equal(name, Controls.CodeEditor.VariableAt(text, offset));

    [AvaloniaFact]
    public async Task ScriptsTestsConsole_Render()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await LocalServer.StartAsync();
        var s = Open("render");
        var spec = new RequestSpec { Url = server.Url + "/echo" };
        spec.Scripts.Pre = "console.log('signing request');";
        spec.Scripts.Test = "pm.test('Status code is 200', () => pm.response.to.have.status(200));\npm.test('has method', () => pm.expect(pm.response.json().method).to.equal('POST'));";
        spec.Assertions.Add(new Assertion(AssertionSource.Time, "", AssertionOp.LessThan, "2000"));
        spec.Captures.Add(new Capture(CaptureSource.JsonPath, "$.method", "lastMethod", VariableScope.Collection));
        var r = s.Store.CreateRequest(s.Store.CreateCollection("Users API"), "List users", spec);
        var vm = new MainWindowViewModel(s, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(r);
        await tab.SendCommand.ExecuteAsync(null);
        vm.Console.IsOpen = true;
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        w.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "Sections").SelectedIndex = 4;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "tests-tab-olive-dark.png"));
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Status code is 200");
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "signing request");
        tab.SelectedSection = 5;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "checks-olive-dark.png"));
        Assert.Contains(w.GetVisualDescendants().OfType<TextBox>(), t => t.IsEffectivelyVisible && t.Text == "lastMethod");
        tab.SelectedSection = 4;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "scripts-olive-dark.png"));
        w.Close();
    }
}

public class SnapshotUiTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Snapshot_ApproveFromTab_ThenChecked()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", new RequestSpec { Url = server.Url + "/echo?v=1" });
        var tab = new RequestTabViewModel(s, r);
        Assert.False(tab.CanApproveSnapshot);
        await tab.SendCommand.ExecuteAsync(null);
        Assert.True(tab.CanApproveSnapshot);
        await tab.ApproveSnapshotAsync();
        Assert.True(tab.HasSnapshot);
        tab.SnapshotIgnore = "$.query";
        tab.SaveSnapshotIgnore();
        Assert.Equal(["$.query"], s.Store.LoadSnapshot(r)!.Ignore);
        tab.Url = server.Url + "/echo?v=2";
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Contains(tab.Response!.Tests, t => t.Name == "response matches snapshot" && t.Passed);
        Assert.Contains(tab.Response.Diff!.Sources, x => x.Label == "Snapshot");
        tab.RemoveSnapshot();
        Assert.False(tab.HasSnapshot);
        Assert.Null(s.Store.LoadSnapshot(r));
    }
}

public class BenchmarkUiTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task BenchmarkPage_RunsAndShowsResults()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "Echo", new RequestSpec { Url = server.Url + "/echo" });
        var vm = new MainWindowViewModel(s, new ThemeManager());
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(r);
        tab.RequestBenchmark();
        var page = Assert.IsType<BenchmarkPageViewModel>(vm.Editor);
        Assert.Equal("Echo", page.Title);
        page.Count = "12";
        page.Concurrency = "3";
        await page.RunCommand.ExecuteAsync(null);
        Assert.NotNull(page.Result);
        Assert.Equal("12 / 12", page.ProgressText);
        Assert.Contains(page.Tiles, t => t.Label == "p95");
        Assert.Contains(page.Tiles, t => t.Label == "requests/s");
        Assert.NotEmpty(page.Bars);
        Assert.All(page.Bars, b => Assert.InRange(b.Height, 0.0, 1.0));
        Assert.Contains(page.Bars, b => b.Height == 1.0);
        Assert.All(page.Bars, b => Assert.Matches(@"^\d+(\.\d)?–\d+(\.\d)? ms: \d+ requests?$", b.Tip));
        Assert.Equal("200 × 12", page.StatusText);
        page.Count = "0";
        await page.RunCommand.ExecuteAsync(null);
        Assert.Contains("at least 1", page.Error);
    }
}

public class BenchmarkRenderTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [AvaloniaFact]
    public async Task Benchmark_Render()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var r = s.Store.CreateRequest(s.Store.CreateCollection("Users API"), "List users", new RequestSpec { Url = server.Url + "/echo" });
        var vm = new MainWindowViewModel(s, new ThemeManager { Mode = AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        vm.Open(r).RequestBenchmark();
        var page = (BenchmarkPageViewModel)vm.Editor!;
        page.Count = "200";
        page.Concurrency = "8";
        await page.RunCommand.ExecuteAsync(null);
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "benchmark-olive-dark.png"));
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "p95");
        w.Close();
    }
}
