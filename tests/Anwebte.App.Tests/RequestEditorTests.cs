using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class RequestEditorTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly WorkspaceSession _session;
    readonly CollectionItem _coll;

    public RequestEditorTests()
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        _session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        _coll = _session.Store.CreateCollection("C");
    }

    public void Dispose()
    {
        _session.Dispose();
        _dir.Dispose();
    }

    RequestTabViewModel Tab(RequestSpec? spec = null) =>
        new(_session, _session.Store.CreateRequest(_coll, "R", spec ?? new RequestSpec { Url = "http://a.test/users" }));

    [Fact]
    public void EditUrl_UpdatesParamsTable()
    {
        var t = Tab();
        t.Url = "http://a.test/users?page=2&q=a%20b";
        Assert.Equal([("page", "2"), ("q", "a b")], t.Params.Rows.Where(r => !r.IsPlaceholder).Select(r => (r.Key, r.Value)));
        Assert.True(t.Params.Rows.Last().IsPlaceholder);
    }

    [Fact]
    public void EditParams_UpdatesUrl()
    {
        var t = Tab();
        t.Params.Rows.Last().Key = "page";
        t.Params.Rows.First(r => r.Key == "page").Value = "3";
        Assert.Equal("http://a.test/users?page=3", t.Url);
        t.Params.Rows.First(r => r.Key == "page").Enabled = false;
        Assert.Equal("http://a.test/users", t.Url);
        Assert.Contains(t.Params.Rows, r => r.Key == "page" && !r.Enabled);
    }

    [Fact]
    public void DisabledParams_SurviveUrlEdits()
    {
        var t = Tab();
        t.Params.Rows.Last().Key = "debug";
        t.Params.Rows.First(r => r.Key == "debug").Enabled = false;
        t.Url = "http://a.test/users?x=1";
        Assert.Equal(["x", "debug"], t.Params.Rows.Where(r => !r.IsPlaceholder).Select(r => r.Key));
    }

    [Fact]
    public void PathSegment_AddsPathVariableRow()
    {
        var t = Tab();
        t.Url = "{{base}}/users/:id/posts/:postId";
        Assert.Equal(["id", "postId"], t.PathVariables.Rows.Where(r => !r.IsPlaceholder).Select(r => r.Key));
        t.PathVariables.Rows[0].Value = "42";
        t.Url = "{{base}}/users/:id";
        Assert.Equal([("id", "42")], t.PathVariables.Rows.Where(r => !r.IsPlaceholder).Select(r => (r.Key, r.Value)));
    }

    [Fact]
    public void Edit_MarksDirty_SaveClears_FileUpdated()
    {
        var t = Tab();
        Assert.False(t.IsDirty);
        t.Method = "POST";
        t.Headers.Rows.Last().Key = "X-Trace";
        Assert.True(t.IsDirty);
        Assert.Equal("R", t.Title);
        t.Save();
        Assert.False(t.IsDirty);
        var back = WorkspaceStore.Open(_session.Workspace.Root).AllRequests().Single();
        Assert.Equal("POST", back.Spec.Method);
        Assert.Equal("X-Trace", Assert.Single(back.Spec.Headers).Key);
    }

    [Fact]
    public void EditingBackToSaved_IsNotDirty()
    {
        var t = Tab();
        t.Method = "POST";
        t.Method = "GET";
        Assert.False(t.IsDirty);
    }

    [Fact]
    public void BodyAndAuthEdits_RoundTripThroughSpec()
    {
        var t = Tab();
        t.Body.Mode = BodyMode.Raw;
        t.Body.Language = RawLanguage.Json;
        t.Body.Raw = "{\"a\":1}";
        t.Auth.Type = "basic";
        t.Auth.Username = "ada";
        t.Auth.Password = "s3cret";
        t.FollowRedirects = false;
        t.TimeoutMs = "5000";
        var spec = t.ToSpec();
        Assert.Equal("{\"a\":1}", spec.Body.Raw);
        Assert.Equal("ada", spec.Auth.Fields["username"]);
        Assert.False(spec.Settings.FollowRedirects);
        Assert.Equal(5000, spec.Settings.TimeoutMs);
        t.Save();
        Assert.Equal("s3cret", _session.Vault.Get(SecretKeys.Auth(t.RelativePath, "password")));
        Assert.DoesNotContain("s3cret", File.ReadAllText(_session.Store.FileOf((RequestItem)_session.Workspace.Find(t.RelativePath)!)));
    }

    [Fact]
    public void PasteCurl_ReplacesRequest_AndCanUndo()
    {
        var t = Tab();
        t.Url = "curl -X POST https://x.test/users -H 'X-A: 1' -d '{\"n\":1}'";
        Assert.Equal("POST", t.Method);
        Assert.Equal("https://x.test/users", t.Url);
        Assert.Equal("X-A", t.Headers.Rows[0].Key);
        Assert.Equal(BodyMode.Raw, t.Body.Mode);
        Assert.True(t.ShowCurlNotice);
        t.UndoCurlPaste();
        Assert.Equal("GET", t.Method);
        Assert.Equal("http://a.test/users", t.Url);
        Assert.False(t.ShowCurlNotice);
    }

    [Fact]
    public async Task Send_ShowsResponse_AndSendButtonTogglesCancel()
    {
        await using var server = await LocalServer.StartAsync();
        var t = Tab(new RequestSpec { Url = server.Url + "/slow" });
        var sending = t.SendCommand.ExecuteAsync(null);
        Assert.True(t.IsSending);
        t.Cancel();
        await sending;
        Assert.False(t.IsSending);
        Assert.Equal("Cancelled", t.Response!.StatusText);

        t.Url = server.Url + "/echo";
        await t.SendCommand.ExecuteAsync(null);
        Assert.Equal("200 OK", t.Response!.StatusText);
    }

    [Fact]
    public void Conflict_ReloadAndKeepMine()
    {
        var t = Tab();
        t.Method = "PUT";
        t.OnExternalChange(WorkspaceChangeKind.Changed);
        Assert.True(t.HasConflict);
        t.KeepMine();
        Assert.False(t.HasConflict);
        Assert.Equal("PUT", t.Method);

        t.OnExternalChange(WorkspaceChangeKind.Changed);
        File.WriteAllText(_session.Store.FileOf((RequestItem)_session.Workspace.Find(t.RelativePath)!),
            "(anwebte) 1\n(name) R\n(method) PATCH\n(url) http://outside\n");
        _session.Reload();
        t.ReloadFromDisk();
        Assert.False(t.HasConflict);
        Assert.Equal("PATCH", t.Method);
        Assert.False(t.IsDirty);
    }

    [Fact]
    public void CleanTab_ReloadsSilently_RemovedBecomesDraft()
    {
        var t = Tab();
        File.WriteAllText(_session.Store.FileOf((RequestItem)_session.Workspace.Find(t.RelativePath)!),
            "(anwebte) 1\n(name) R\n(method) DELETE\n(url) http://outside\n");
        _session.Reload();
        t.OnExternalChange(WorkspaceChangeKind.Changed);
        Assert.Equal("DELETE", t.Method);
        t.OnExternalChange(WorkspaceChangeKind.Removed);
        Assert.True(t.IsDraft);
        Assert.True(t.IsDirty);
    }

    [Fact]
    public void SensitiveAuthField_ShowsVaultHint()
    {
        var t = Tab();
        t.Auth.Type = "bearer";
        t.Auth.Token = "{{tok}}";
        Assert.False(t.Auth.TokenInVault);
        t.Auth.Token = "literal";
        Assert.True(t.Auth.TokenInVault);
    }

    [Fact]
    public void Auth_InheritShowsSource()
    {
        _coll.Auth = new AuthSpec { Type = "bearer" };
        _session.Store.SaveFolder(_coll);
        var t = Tab();
        Assert.Equal("inherit", t.Auth.Type);
        Assert.Equal("Uses Bearer token from C", t.Auth.InheritedFrom);
    }

    [Fact]
    public void Tabs_OpenReusesAndRestores()
    {
        var themes = new ThemeManager();
        var a = _session.Store.CreateRequest(_coll, "A");
        var b = _session.Store.CreateRequest(_coll, "B");
        var vm = new MainWindowViewModel(_session, themes);
        vm.Open(a);
        vm.Open(b);
        vm.Open(a);
        Assert.Equal(2, vm.Tabs.Count);
        Assert.Equal("A", vm.ActiveTab!.Title);
        vm.Close(vm.Tabs[1]);
        Assert.Equal(["collections/c/a"], _session.State.Tabs);
        var again = new MainWindowViewModel(_session, themes);
        Assert.Equal("A", Assert.Single(again.Tabs).Title);
    }

    [Fact]
    public void RenameInSidebar_UpdatesOpenTab()
    {
        var vm = new MainWindowViewModel(_session, new ThemeManager());
        var r = _session.Store.CreateRequest(_coll, "Old");
        vm.SidebarVm.Rebuild();
        vm.Open(r);
        vm.SidebarVm.Rename(vm.SidebarVm.Find(r.RelativePath)!, "New");
        Assert.Equal("collections/c/new", vm.ActiveTab!.RelativePath);
        Assert.Equal("New", vm.ActiveTab.Title);
    }
}
