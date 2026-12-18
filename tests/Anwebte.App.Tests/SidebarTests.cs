using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class SidebarTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly WorkspaceSession _session;
    readonly SidebarViewModel _vm;

    public SidebarTests()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        _session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var c = _session.Store.CreateCollection("Users API");
        _session.Store.CreateRequest(c, "List users");
        var admin = _session.Store.CreateFolder(c, "Admin");
        _session.Store.CreateRequest(admin, "Delete user", new RequestSpec { Method = "DELETE" });
        _session.Store.CreateRequest(c, "Create user", new RequestSpec { Method = "POST" });
        _vm = new SidebarViewModel(_session);
    }

    public void Dispose()
    {
        _session.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void Tree_ReflectsWorkspaceOrder()
    {
        var coll = Assert.Single(_vm.Collections);
        Assert.Equal("Users API", coll.Name);
        Assert.Equal(3, coll.Count);
        Assert.Equal(["List users", "Admin", "Create user"], coll.Children.Select(c => c.Name));
        Assert.Equal("GET", coll.Children[0].Method);
        Assert.Null(coll.Children[1].Method);
        Assert.Equal(1, coll.Children[1].Count);
        Assert.Equal("DELETE", coll.Children[1].Children[0].Method);
    }

    [Fact]
    public void Rename_RenamesFileOnDisk()
    {
        var node = _vm.Collections[0].Children[0];
        _vm.Rename(node, "All users");
        Assert.True(File.Exists(Path.Combine(_session.Workspace.Root, "collections", "users-api", "all-users.req.piml")));
        Assert.Equal("All users", _vm.Collections[0].Children[0].Name);
    }

    [Fact]
    public void NewRequest_GoesIntoSelectedFolder_AndOpens()
    {
        RequestItem? opened = null;
        _vm.OpenRequest += r => opened = r;
        _vm.Selected = _vm.Collections[0].Children[1];
        _vm.NewRequest();
        Assert.NotNull(opened);
        Assert.Equal("collections/users-api/admin/new-request", opened!.RelativePath);
        Assert.Equal(2, _vm.Collections[0].Children[1].Children.Count);
        Assert.True(_vm.Collections[0].Children[1].IsExpanded);
    }

    [Fact]
    public void NewRequest_WithNoCollection_CreatesOne()
    {
        _session.Store.Delete(_session.Workspace.Collections[0]);
        _vm.Rebuild();
        _vm.NewRequest();
        Assert.Equal("My collection", Assert.Single(_vm.Collections).Name);
    }

    [Fact]
    public void Move_UpdatesOrderFiles()
    {
        var create = _vm.Collections[0].Children[2];
        _vm.MoveNode(create, _vm.Collections[0], 0);
        Assert.Equal(["Create user", "List users", "Admin"], _vm.Collections[0].Children.Select(c => c.Name));
        var back = WorkspaceStore.Open(_session.Workspace.Root);
        Assert.Equal(["Create user", "List users", "Admin"], back.Collections[0].Children.Select(c => c.Name));
    }

    [Fact]
    public void MoveIntoRequest_DropsIntoItsFolder()
    {
        var list = _vm.Collections[0].Children[0];
        var delete = _vm.Collections[0].Children[1].Children[0];
        _vm.DropOn(list, delete);
        Assert.Equal(["Delete user", "List users", "Admin", "Create user"], _vm.Collections[0].Children.Select(c => c.Name));
    }

    [Fact]
    public void DuplicateAndDelete()
    {
        var node = _vm.Collections[0].Children[0];
        _vm.Duplicate(node);
        Assert.Equal("List users copy", _vm.Collections[0].Children[1].Name);
        _vm.Delete(_vm.Collections[0].Children[1]);
        Assert.Equal(3, _vm.Collections[0].Children.Count);
    }

    [Fact]
    public void ExpansionSurvivesRebuild()
    {
        _vm.Collections[0].Children[1].IsExpanded = true;
        _vm.Rebuild();
        Assert.True(_vm.Collections[0].Children[1].IsExpanded);
    }

    [Fact]
    public void ExternalStructureChange_RebuildsTree()
    {
        Thread.Sleep(300);
        File.WriteAllText(Path.Combine(_session.Workspace.Root, "collections", "users-api", "outside.req.piml"),
            "(anwebte) 1\n(name) From git\n(method) PUT\n(url) http://x\n");
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && !_vm.Collections[0].Children.Any(c => c.Name == "From git")) Thread.Sleep(50);
        Assert.Contains(_vm.Collections[0].Children, c => c.Name == "From git" && c.Method == "PUT");
    }

    [Fact]
    public void Problems_GroupShownForLoadErrors()
    {
        Assert.False(_vm.HasProblems);
        File.WriteAllText(Path.Combine(_session.Workspace.Root, "collections", "users-api", "bad.req.piml"), "(name) x\n\t(bad)\n");
        _session.Reload();
        _vm.Rebuild();
        Assert.True(_vm.HasProblems);
        Assert.Equal("collections/users-api/bad.req.piml", Assert.Single(_vm.Problems).RelativePath);
    }

    [Fact]
    public void ClickRequest_RaisesOpenRequest()
    {
        RequestItem? opened = null;
        _vm.OpenRequest += r => opened = r;
        _vm.Activate(_vm.Collections[0].Children[0]);
        Assert.Equal("List users", opened!.Name);
    }

    [Fact]
    public void Environments_ShowActiveDot()
    {
        var env = _session.Store.CreateEnvironment("Local");
        _session.Store.CreateEnvironment("Prod");
        _session.ActiveEnvironment = env;
        _vm.Rebuild();
        Assert.Equal(["Local", "Prod"], _vm.Environments.Select(e => e.Name));
        Assert.True(_vm.Environments[0].IsActive);
        Assert.False(_vm.Environments[1].IsActive);
    }

    [Fact]
    public void History_GroupsByDay()
    {
        _session.History.Add(new HistoryEntry(DateTimeOffset.Now, "GET", "http://a", 200, 1, 1, null, new RequestSpec(), null));
        _session.History.Add(new HistoryEntry(DateTimeOffset.Now.AddDays(-1), "GET", "http://b", 200, 1, 1, null, new RequestSpec(), null));
        _vm.Rebuild();
        Assert.Equal(["Today", "Yesterday"], _vm.History.Select(h => h.Label));
        Assert.Equal(1, _vm.History[0].Count);
        Assert.Equal(1, _vm.SentToday);
    }
}
