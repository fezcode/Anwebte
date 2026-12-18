using Anwebte.App.ViewModels;
using Anwebte.Core.Flows;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

/// <summary>Fixes from the 1.0 review of Flows.</summary>
public class ReviewFix100Tests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    WorkspaceSession Open(string name = "ws") { var root = _dir.File(name); WorkspaceStore.Create(root, "W"); return WorkspaceSession.Open(root, new AppPaths(_dir.File("home-" + name)), new FakeProtector(), a => a()); }

    [Fact]
    public void Flow_UnsavedEdits_AreOfferedAndKeptOnClose()
    {
        var s = Open();
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        vm.OpenFlows();
        var page = (FlowsPageViewModel)vm.Editor!;
        page.NewName = "Keep me";
        page.NewFlow();
        var editor = page.Editor!;
        editor.AddNode(FlowNodeKind.Output);
        Assert.Contains("Keep me", vm.UnsavedItems());
        Assert.True(vm.SaveAll());
        Assert.Empty(vm.UnsavedItems());
        Assert.Equal(2, new FlowFiles(s.Workspace.Root).Load(editor.Slug)!.Nodes.Count);

        // Closing without saving keeps the edits too.
        editor.AddNode(FlowNodeKind.Delay);
        vm.Dispose();
        Assert.Equal(3, new FlowFiles(s.Workspace.Root).Load(editor.Slug)!.Nodes.Count);
    }

    [Fact]
    public async Task Flow_Run_MasksSecretsScriptsSet()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = Open();
        var env = s.Store.CreateEnvironment("Dev");
        env.Variables.Add(new VariableDef("token", "", Secret: true));
        s.Store.SaveEnvironment(env);
        s.ActiveEnvironment = s.Workspace.Environments.Single();
        var c = s.Store.CreateCollection("Auth");
        var login = s.Store.CreateRequest(c, "Login", new RequestSpec { Url = server.Url + "/echo" });
        login.Spec.Scripts.Test = "pm.environment.set('token', 'runtime-' + 's3cret-tok');";
        s.Store.Save(login);
        var use = s.Store.CreateRequest(c, "Use", new RequestSpec { Url = server.Url + "/echo?t={{token}}" });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        vm.OpenFlows();
        var page = (FlowsPageViewModel)vm.Editor!;
        page.NewFlow();
        var e = page.Editor!;
        var start = e.Nodes.Single();
        var a = e.AddRequestNode(e.Requests.Single(r => r.Path == login.RelativePath));
        var b = e.AddRequestNode(e.Requests.Single(r => r.Path == use.RelativePath));
        var o = e.AddNode(FlowNodeKind.Output);
        e.Connect(start, "out", a);
        e.Connect(a, "success", b);
        e.Connect(b, "success", o);
        await e.RunAsync();
        Assert.Equal("ok", o.Status);
        Assert.DoesNotContain("runtime-s3cret-tok", o.Detail);
        Assert.DoesNotContain(e.Log, l => l.Text.Contains("runtime-s3cret-tok"));
        Assert.DoesNotContain("runtime-s3cret-tok", e.OutputsText);
        Assert.Contains("t=", e.OutputsText);
    }

    [Fact]
    public void Flow_LeavingWhenSaveFails_StaysAndSays()
    {
        using var s = Open();
        var page = new FlowsPageViewModel(s);
        page.NewName = "Locked";
        page.NewFlow();
        var editor = page.Editor!;
        editor.AddNode(FlowNodeKind.Output);
        var file = Path.Combine(s.Workspace.Root, "flows", editor.Slug + FlowFiles.Extension);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            page.NewName = "Next";
            page.NewFlow();
            Assert.Same(editor, page.Editor);
            Assert.True(editor.IsDirty);
            Assert.Contains("save", page.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }
}
