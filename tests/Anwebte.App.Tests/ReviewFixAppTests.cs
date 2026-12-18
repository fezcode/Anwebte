using Avalonia.Headless;
using Anwebte.App.Theming;
using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;

namespace Anwebte.App.Tests;

public class ReviewFixAppTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly WorkspaceSession _session;
    readonly CollectionItem _coll;

    public ReviewFixAppTests()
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

    RequestTabViewModel Tab(RequestSpec? spec = null) => new(_session, _session.Store.CreateRequest(_coll, "R", spec ?? new RequestSpec()));

    // Critical 1 (app side)
    [Fact]
    public void PasteBrowserCurl_SavedFileHasNoCredentials_CookiesInJar()
    {
        var t = Tab();
        t.Url = "curl 'https://api.test/me' -H 'authorization: Bearer abc.def' -H 'cookie: sid=1'";
        Assert.Contains("vault", t.CurlNotice);
        Assert.Contains("cookie", t.CurlNotice);
        t.Save();
        var text = File.ReadAllText(_session.Store.FileOf((RequestItem)_session.Workspace.Find(t.RelativePath)!));
        Assert.DoesNotContain("abc.def", text);
        Assert.DoesNotContain("sid=1", text);
        Assert.Equal("sid=1", _session.Cookies.HeaderFor(new Uri("https://api.test/me")));
    }

    // Important 2
    [Fact]
    public void EnvironmentPage_SavesIntoLiveModelAfterReload()
    {
        var env = _session.Store.CreateEnvironment("Local");
        var page = new EnvironmentEditorViewModel(_session, env);
        _session.Reload();
        page.Rows.Last().Key = "base";
        page.Rows.First(r => r.Key == "base").Initial = "http://after-reload";
        page.Save();
        var live = _session.Workspace.Environments.Single();
        Assert.Equal("http://after-reload", live.Variables.Single().Value);
        _session.ActiveEnvironment = live;
        Assert.Equal("http://after-reload", _session.ScopesFor(_session.Store.CreateRequest(_coll, "X")).Environment["base"]);
    }

    [Fact]
    public void EnvironmentPage_DeleteAfterReload_RemovesFromModel()
    {
        var env = _session.Store.CreateEnvironment("Local");
        var page = new EnvironmentEditorViewModel(_session, env);
        _session.Reload();
        page.Delete();
        Assert.Empty(_session.Workspace.Environments);
    }

    // Important 3
    [Fact]
    public void Save_WhenFileLocked_ReportsErrorInsteadOfThrowing()
    {
        string? reported = null;
        _session.Error += m => reported = m;
        var t = Tab();
        t.Method = "POST";
        var file = _session.Store.FileOf((RequestItem)_session.Workspace.Find(t.RelativePath)!);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(t.Save());
        }
        Assert.NotNull(reported);
        Assert.True(t.IsDirty);
    }

    [Fact]
    public async Task Send_InvalidMethod_IsErrorResult()
    {
        var t = Tab(new RequestSpec { Url = "http://127.0.0.1:9/" });
        t.Method = "BAD METHOD";
        await t.SendCommand.ExecuteAsync(null);
        Assert.True(t.Response!.IsError);
        Assert.Contains("method", t.Response.ErrorText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SidebarRename_Failure_ReportsError()
    {
        string? reported = null;
        _session.Error += m => reported = m;
        var vm = new SidebarViewModel(_session);
        var node = vm.Find(_coll.RelativePath)!;
        using (new FileStream(Path.Combine(_session.Workspace.Root, "collections", "c", "collection.piml"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            vm.Rename(node, "Renamed");
        }
        Assert.NotNull(reported);
    }

    // Important 4
    [Fact]
    public void Unsaved_ListsDirtyTabsAndPages_SaveAllSaves()
    {
        var vm = new MainWindowViewModel(_session, new ThemeManager());
        var a = _session.Store.CreateRequest(_coll, "A");
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(a);
        tab.Method = "PUT";
        var page = vm.OpenEnvironment(_session.Store.CreateEnvironment("Local"));
        page.Rows.Last().Key = "k";
        Assert.Equal(["A", "Local"], vm.UnsavedItems());
        Assert.True(vm.SaveAll());
        Assert.Empty(vm.UnsavedItems());
        Assert.Equal("PUT", WorkspaceStore.Open(_session.Workspace.Root).AllRequests().Single(r => r.Name == "A").Spec.Method);
    }

    // Important 6
    [Fact]
    public void SecretCurrentValue_GoesToVaultNotState()
    {
        var env = _session.Store.CreateEnvironment("Local");
        env.Variables.Add(new VariableDef("token", "init", Secret: true));
        _session.Store.SaveEnvironment(env);
        var page = new EnvironmentEditorViewModel(_session, env);
        page.Rows[0].Current = "mine";
        Assert.False(_session.State.Current.TryGetValue(VariableScopes.EnvStateId("local"), out var c) && c.ContainsKey("token"));
        Assert.Equal("mine", _session.Vault.Get(SecretKeys.Current(VariableScopes.EnvStateId("local"), "token")));
        Assert.Equal("mine", new EnvironmentEditorViewModel(_session, env).Rows[0].Current);
    }

    // Important 9
    [Fact]
    public void FolderSettings_EditAuthAndVariables()
    {
        var vm = new MainWindowViewModel(_session, new ThemeManager());
        vm.SidebarVm.ShowFolderSettings(vm.SidebarVm.Find(_coll.RelativePath)!);
        var page = Assert.IsType<FolderEditorViewModel>(vm.Editor);
        page.Auth.Type = "bearer";
        page.Auth.Token = "{{tok}}";
        page.Variables.Rows.Last().Key = "v";
        page.Variables.Rows.First(r => r.Key == "v").Initial = "1";
        page.Description = "About C";
        Assert.True(page.Save());
        var back = WorkspaceStore.Open(_session.Workspace.Root).Collections.Single();
        Assert.Equal("bearer", back.Auth.Type);
        Assert.Equal([new VariableDef("v", "1")], back.Variables);
        Assert.Equal("About C", back.Description);
    }

    [Fact]
    public void HistoryDay_ListsEntries_AndSavesAsRequest()
    {
        _session.History.Add(new Core.State.HistoryEntry(DateTimeOffset.Now, "POST", "http://a.test/x", 201, 12, 3, null,
            new RequestSpec { Method = "POST", Url = "http://a.test/x" }, "{}"));
        var vm = new MainWindowViewModel(_session, new ThemeManager());
        vm.SidebarVm.Rebuild();
        vm.SidebarVm.ActivateHistory(vm.SidebarVm.History[0]);
        var page = Assert.IsType<HistoryDayPageViewModel>(vm.Editor);
        var entry = Assert.Single(page.Entries);
        Assert.Equal("POST", entry.Method);
        var tab = page.SaveAsRequest(entry);
        Assert.Equal("http://a.test/x", tab.Url);
        Assert.Same(tab, vm.ActiveTab);
    }

    // Important 11
    [Fact]
    public void CustomMethod_IsAnOption_AndNullSelectionIsIgnored()
    {
        var t = Tab(new RequestSpec { Method = "PURGE", Url = "http://x/" });
        Assert.Contains("PURGE", t.MethodOptions);
        t.MethodChoice = null;
        Assert.Equal("PURGE", t.Method);
        t.MethodChoice = "GET";
        Assert.Equal("GET", t.Method);
    }
}

public class ReviewFixRenderTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    (Views.MainWindow w, MainWindowViewModel vm, CollectionItem coll) Window()
    {
        new ThemeManager { Mode = AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var session = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector());
        var coll = session.Store.CreateCollection("C");
        var vm = new MainWindowViewModel(session, new ThemeManager { Mode = AppearanceMode.Dark });
        var w = new Views.MainWindow { DataContext = vm, Width = 1180, Height = 720 };
        w.Show();
        return (w, vm, coll);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void CustomMethod_RendersWithoutCrash()
    {
        var (w, vm, coll) = Window();
        var r = vm.Session.Store.CreateRequest(coll, "Purge", new RequestSpec { Method = "PURGE", Url = "http://x/" });
        vm.SidebarVm.Rebuild();
        var tab = vm.Open(r);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("PURGE", tab.Method);
        Assert.False(tab.IsDirty);
        w.Close();
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void FolderAndHistoryPages_Render()
    {
        var (w, vm, coll) = Window();
        vm.Session.History.Add(new Core.State.HistoryEntry(DateTimeOffset.Now, "GET", "http://a/", 200, 5, 1, null, new RequestSpec(), null));
        vm.SidebarVm.Rebuild();
        vm.SidebarVm.ShowFolderSettings(vm.SidebarVm.Find(coll.RelativePath)!);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "folder-settings-olive-dark.png"));
        vm.SidebarVm.ActivateHistory(vm.SidebarVm.History[0]);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "history-olive-dark.png"));
        Assert.IsType<HistoryDayPageViewModel>(vm.Editor);
        w.Close();
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void ClosingWithUnsavedWork_KeepsWindowOpen()
    {
        var (w, vm, coll) = Window();
        var r = vm.Session.Store.CreateRequest(coll, "A");
        vm.SidebarVm.Rebuild();
        vm.Open(r).Method = "POST";
        var closed = false;
        IReadOnlyList<string>? asked = null;
        w.Closed += (_, _) => closed = true;
        w.AskUnsaved = items => { asked = items; return Task.FromResult(2); };
        w.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(["A"], asked);
        Assert.False(closed);
        w.AskUnsaved = _ => Task.FromResult(1);
        w.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(closed);
    }
}
