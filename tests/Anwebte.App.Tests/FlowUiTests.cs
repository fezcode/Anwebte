using Anwebte.App.ViewModels;
using Anwebte.Core.Flows;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class FlowUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    WorkspaceSession Open(string name = "ws") { var root = _dir.File(name); WorkspaceStore.Create(root, "W"); return WorkspaceSession.Open(root, new AppPaths(_dir.File("home-" + name)), new FakeProtector(), a => a()); }

    [Fact]
    public void FlowEditor_AddConnectSave()
    {
        using var s = Open();
        var c = s.Store.CreateCollection("Users");
        var req = s.Store.CreateRequest(c, "List users", new RequestSpec { Url = "http://127.0.0.1:9/users" });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        vm.OpenFlows();
        var page = Assert.IsType<FlowsPageViewModel>(vm.Editor);
        Assert.Empty(page.Flows);
        page.NewName = "Users chain";
        page.NewFlow();
        var editor = page.Editor!;
        Assert.Equal("Users chain", editor.Name);
        // A new flow starts with a Start node.
        var start = Assert.Single(editor.Nodes);
        Assert.Equal(FlowNodeKind.Start, start.Kind);

        var request = editor.AddRequestNode(Assert.Single(editor.Requests, r => r.Path == req.RelativePath));
        Assert.Equal("List users", request.Title);
        var check = editor.AddNode(FlowNodeKind.If);
        var output = editor.AddNode(FlowNodeKind.Output);
        Assert.Equal(4, editor.Nodes.Select(n => n.Id).Distinct().Count());
        // New nodes do not land on top of each other.
        Assert.Equal(4, editor.Nodes.Select(n => (n.X, n.Y)).Distinct().Count());

        Assert.True(editor.Connect(start, "out", request));
        Assert.True(editor.Connect(request, "success", check));
        Assert.True(editor.Connect(check, "true", output));
        Assert.False(editor.Connect(check, "true", output), "the same wire twice");
        Assert.False(editor.Connect(output, "out", start), "Output has no ports");
        Assert.False(editor.Connect(request, "fail", start), "nothing goes into Start");
        Assert.False(editor.Connect(check, "maybe", output), "If has no maybe port");
        Assert.Equal(3, editor.Edges.Count);
        Assert.True(editor.IsDirty);

        // The edge layer draws from the source port to the target's input.
        var edge = editor.Edges.Single(e => e.From == request);
        Assert.Equal(request.PortPoint("success"), edge.Start);
        Assert.Equal(check.InputPoint, edge.End);
        check.MoveBy(40, 25);
        Assert.Equal(check.InputPoint, editor.Edges.Single(e => e.From == request).End);

        check.Expression = "value.status === 200";
        editor.Selected = request;
        editor.SelectedInputs = "page = 2\nlimit = value.limit";
        editor.Save();
        Assert.False(editor.IsDirty);
        Assert.Single(page.Flows);

        var loaded = new FlowFiles(s.Workspace.Root).Load(page.Flows[0].Slug)!;
        Assert.Equal(4, loaded.Nodes.Count);
        Assert.Equal(3, loaded.Edges.Count);
        Assert.Equal("value.status === 200", loaded.Node(check.Id)!.Expression);
        Assert.Equal("value.limit", loaded.Node(request.Id)!.Inputs["limit"]);
        Assert.Equal(check.X, loaded.Node(check.Id)!.X);

        // Removing a node removes its wires.
        editor.Remove(check);
        Assert.Single(editor.Edges);
        page.DeleteFlow(page.Flows[0]);
        Assert.Empty(page.Flows);
        Assert.Null(page.Editor);
    }

    [Fact]
    public async Task FlowEditor_Run_Statuses()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = Open();
        s.Vault.Set("env/x/secret", "s3cr3t-flow-value");
        var c = s.Store.CreateCollection("Echo");
        var req = s.Store.CreateRequest(c, "Echo", new RequestSpec { Url = server.Url + "/echo?who={{who}}" });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        vm.OpenFlows();
        var page = (FlowsPageViewModel)vm.Editor!;
        page.NewName = "Echo";
        page.NewFlow();
        var editor = page.Editor!;
        var start = editor.Nodes.Single();
        start.Expression = "{ \"who\": \"ada\", \"token\": \"s3cr3t-flow-value\" }";
        var echo = editor.AddRequestNode(editor.Requests.Single(r => r.Path == req.RelativePath));
        editor.Selected = echo;
        editor.SelectedInputs = "who = value.who";
        var broken = editor.AddNode(FlowNodeKind.Evaluate);
        broken.Expression = "value.nope.deeper";
        var output = editor.AddNode(FlowNodeKind.Output);
        var never = editor.AddNode(FlowNodeKind.Output);
        var secret = editor.AddNode(FlowNodeKind.Output);
        editor.Connect(start, "out", echo);
        editor.Connect(echo, "success", output);
        editor.Connect(start, "out", broken);
        editor.Connect(broken, "out", never);
        editor.Connect(start, "out", secret);

        await editor.RunAsync();
        Assert.False(editor.IsRunning);
        Assert.Equal("ok", start.Status);
        Assert.Equal("ok", echo.Status);
        Assert.Equal("error", broken.Status);
        Assert.Contains("nope", broken.Detail);
        Assert.Equal("", never.Status);
        Assert.Equal("ok", output.Status);
        Assert.Contains("who=ada", output.Detail);
        Assert.Contains(editor.Log, l => l.Node == "Echo" && l.Text.Contains("200"));
        Assert.Contains("failed", editor.Summary);
        // Secret values never show in the log, details or outputs.
        Assert.DoesNotContain("s3cr3t-flow-value", secret.Detail);
        Assert.DoesNotContain(editor.Log, l => l.Text.Contains("s3cr3t-flow-value"));
        Assert.DoesNotContain("s3cr3t-flow-value", editor.OutputsText);

        // Editing after a run clears the statuses.
        editor.AddNode(FlowNodeKind.Delay);
        Assert.Equal("", echo.Status);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task FlowEditor_Render()
    {
        new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await LocalServer.StartAsync();
        var s = Open("render");
        var c = s.Store.CreateCollection("Shop");
        var login = s.Store.CreateRequest(c, "Log in", new RequestSpec { Method = "POST", Url = server.Url + "/echo" });
        var orders = s.Store.CreateRequest(c, "List orders", new RequestSpec { Url = server.Url + "/echo?orders=1" });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark });
        vm.OpenFlows();
        var page = (FlowsPageViewModel)vm.Editor!;
        page.NewName = "Checkout smoke test";
        page.NewFlow();
        var e = page.Editor!;
        var start = e.Nodes.Single();
        start.Expression = "{ \"user\": \"ada\" }";
        var a = e.AddRequestNode(e.Requests.Single(r => r.Path == login.RelativePath));
        var b = e.AddRequestNode(e.Requests.Single(r => r.Path == orders.RelativePath));
        var check = e.AddNode(FlowNodeKind.If);
        check.Title = "Has orders?";
        check.Expression = "value.status === 200";
        var keep = e.AddNode(FlowNodeKind.Set);
        keep.Variable = "orders";
        keep.Expression = "value.body";
        var done = e.AddNode(FlowNodeKind.Output);
        done.Title = "Result";
        var none = e.AddNode(FlowNodeKind.Output);
        none.Title = "Empty";
        e.Connect(start, "out", a);
        e.Connect(a, "success", b);
        e.Connect(b, "success", check);
        e.Connect(check, "true", keep);
        e.Connect(check, "false", none);
        e.Connect(keep, "out", done);
        e.Save();
        page.NewName = "Nightly cleanup";
        page.NewFlow();
        page.Open(page.Flows.Single(f => f.Name == "Checkout smoke test"));
        await page.Editor!.RunAsync();
        page.Editor.Selected = page.Editor.Nodes.Single(n => n.Title == "Has orders?");
        Assert.Equal(2, page.Flows.Count);

        var w = new Views.MainWindow { DataContext = vm, Width = 1400, Height = 820 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "flows-olive-dark.png"));
        w.Close();
        s.Dispose();
    }
}
