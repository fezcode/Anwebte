using System.Collections.Concurrent;
using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class WorkspaceSessionTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly AppPaths _paths;

    public WorkspaceSessionTests() => _paths = new AppPaths(_dir.File("home"));

    public void Dispose() => _dir.Dispose();

    WorkspaceSession NewSession(out CollectionItem coll)
    {
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, _paths, new FakeProtector(), a => a());
        coll = s.Store.CreateCollection("C");
        return s;
    }

    [Fact]
    public async Task Send_UsesUnsavedEdits_AndRecordsHistory()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = NewSession(out var coll);
        var r = s.Store.CreateRequest(coll, "R", new RequestSpec { Url = server.Url + "/echo?saved=1" });
        var editing = r.Spec.Clone();
        editing.Url = server.Url + "/echo?unsaved=1";
        var result = (await s.SendAsync(r, editing, default)).Response;
        Assert.Equal(200, result.Status);
        Assert.Contains("unsaved=1", result.Body!.ReadText());
        var entry = Assert.Single(s.History.Day(DateOnly.FromDateTime(DateTime.Now)));
        Assert.Contains("unsaved=1", entry.Url);
        Assert.Equal(200, entry.Status);
    }

    [Fact]
    public async Task Send_BadUrl_ReturnsErrorResult()
    {
        using var s = NewSession(out var coll);
        var r = s.Store.CreateRequest(coll, "R", new RequestSpec { Url = "ftp://nope" });
        var result = (await s.SendAsync(r, r.Spec, default)).Response;
        Assert.True(result.IsError);
        Assert.Contains("URL", result.ErrorMessage);
    }

    [Fact]
    public async Task Send_UsesActiveEnvironmentAndSecret()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = NewSession(out var coll);
        var env = s.Store.CreateEnvironment("Local");
        env.Variables.Add(new VariableDef("base", server.Url));
        env.Variables.Add(new VariableDef("tok", "s3cret", Secret: true));
        s.Store.SaveEnvironment(env);
        s.ActiveEnvironment = env;
        var spec = new RequestSpec { Url = "{{base}}/echo" };
        spec.Headers.Add(new KeyValueRow("X-Test", "{{tok}}"));
        var r = s.Store.CreateRequest(coll, "R", spec);
        var result = (await s.SendAsync(r, r.Spec, default)).Response;
        Assert.Contains("\"header\":\"s3cret\"", result.Body!.ReadText());
    }

    [Fact]
    public void MissingSecrets_ListsSecretVarWithoutVaultValue()
    {
        using var s = NewSession(out var coll);
        File.WriteAllText(Path.Combine(s.Workspace.Root, "environments", "prod.env.piml"),
            "(anwebte) 1\n(name) Prod\n(variables)\n  > (item)\n    (key) token\n    (secret) true\n");
        var r = s.Store.CreateRequest(coll, "R");
        File.AppendAllText(s.Store.FileOf(r), "(auth)\n  (type) bearer\n  (vault)\n    > token\n");
        s.Reload();
        var missing = s.MissingSecrets();
        Assert.Contains(missing, m => m.VaultKey == "env/prod/token");
        Assert.Contains(missing, m => m.VaultKey == "auth/collections/c/r/token");
        s.Vault.Set("env/prod/token", "x");
        Assert.DoesNotContain(s.MissingSecrets(), m => m.VaultKey == "env/prod/token");
    }

    [Fact]
    public void ActiveEnvironment_Persists()
    {
        var root = _dir.File("ws");
        using (var s = NewSession(out _))
        {
            s.ActiveEnvironment = s.Store.CreateEnvironment("Staging");
        }
        using var again = WorkspaceSession.Open(root, _paths, new FakeProtector(), a => a());
        Assert.Equal("staging", again.ActiveEnvironment?.Slug);
    }

    sealed class Target(string path) : IConflictTarget
    {
        public string RelativePath { get; set; } = path;
        public bool IsDirty { get; set; } = true;
        public BlockingCollection<WorkspaceChangeKind> Seen { get; } = new();
        public void OnExternalChange(WorkspaceChangeKind kind) => Seen.Add(kind);
    }

    [Fact]
    public void ExternalChange_DirtyTab_RaisesConflict()
    {
        using var s = NewSession(out var coll);
        var r = s.Store.CreateRequest(coll, "R");
        var target = new Target(r.RelativePath);
        s.Track(target);
        Thread.Sleep(300);
        File.AppendAllText(s.Store.FileOf(r), "(description) outside\n");
        Assert.True(target.Seen.TryTake(out var kind, 3000));
        Assert.Equal(WorkspaceChangeKind.Changed, kind);
        Assert.Equal("outside", ((RequestItem)s.Workspace.Find(r.RelativePath)!).Spec.Description);
    }

    [Fact]
    public void ExternalSidecarChange_MapsToRequest()
    {
        using var s = NewSession(out var coll);
        var spec = new RequestSpec();
        spec.Body.Mode = BodyMode.Raw;
        spec.Body.Raw = "a\r\nb";
        var r = s.Store.CreateRequest(coll, "R", spec);
        var target = new Target(r.RelativePath);
        s.Track(target);
        Thread.Sleep(300);
        File.WriteAllText(Path.Combine(s.Workspace.Root, "collections", "c", "r.body.json"), "changed\r\n");
        Assert.True(target.Seen.TryTake(out var kind, 3000));
        Assert.Equal(WorkspaceChangeKind.Changed, kind);
    }
}

public class WorkspaceMissingTests
{
    [Fact]
    public void DeletedWorkspace_RaisesMissing_AndDoesNotThrow()
    {
        using var dir = new TempDir();
        var root = dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(dir.File("home")), new FakeProtector(), a => a());
        var missing = new ManualResetEventSlim();
        s.WorkspaceMissing += () => missing.Set();
        Thread.Sleep(300);
        Directory.Delete(root, true);
        Assert.True(missing.Wait(3000));
        Assert.True(s.IsMissing);
    }
}

public class SessionScriptTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Send_RunsScripts_PersistsVariables_RecordsTests()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var env = s.Store.CreateEnvironment("Dev");
        s.Store.SaveEnvironment(env);
        s.ActiveEnvironment = s.Workspace.Environments.Single();
        var spec = new RequestSpec { Url = server.Url + "/echo" };
        spec.Scripts = new ScriptSet { Pre = "pm.request.headers.add({key: 'X-Test', value: '1'});",
            Test = "pm.test('status', () => pm.response.to.have.status(200)); pm.environment.set('seen', pm.response.json().header || 'none');" };
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", spec);
        var outcome = await s.SendAsync(r, r.Spec, default);
        Assert.True(Assert.Single(outcome.Tests).Passed);
        Assert.Equal("1", s.ScopesFor(r).Environment["seen"]);
        var entry = s.History.Day(DateOnly.FromDateTime(DateTime.Now)).Last();
        Assert.Equal([("status", true)], entry.Tests!.Select(t => (t.Name, t.Passed)));
        // History keeps the request as edited, not as the scripts changed it (scripts can put resolved secrets in it).
        Assert.DoesNotContain(entry.Request.Headers, h => h.Key == "X-Test");
    }

    [Fact]
    public async Task Send_ScriptsRunOffTheCallingThread()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws2");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home2")), new FakeProtector(), a => a());
        var spec = new RequestSpec { Url = server.Url + "/echo" };
        spec.Scripts.Pre = "const end = Date.now() + 400; while (Date.now() < end) {}";
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", spec);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var task = s.SendAsync(r, r.Spec, default);
        Assert.True(sw.ElapsedMilliseconds < 200, $"the caller was blocked for {sw.ElapsedMilliseconds} ms");
        Assert.Equal(200, (await task).Response.Status);
    }

    [Fact]
    public async Task History_NeverHoldsScriptResolvedSecrets()
    {
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws3");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home3")), new FakeProtector(), a => a());
        var env = s.Store.CreateEnvironment("Dev");
        env.Variables.Add(new VariableDef("token", "", Secret: true));
        s.Store.SaveEnvironment(env);
        s.Vault.Set(Core.State.SecretKeys.Env(env.Slug, "token"), "sup3r-s3cret");
        s.ActiveEnvironment = s.Workspace.Environments.Single();
        var spec = new RequestSpec { Url = server.Url + "/echo" };
        spec.Scripts.Pre = "pm.request.headers.upsert({ key: 'Authorization', value: 'Bearer ' + pm.environment.get('token') });";
        var r = s.Store.CreateRequest(s.Store.CreateCollection("C"), "R", spec);
        await s.SendAsync(r, r.Spec, default);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(s.StateDir, "history"))) Assert.DoesNotContain("sup3r-s3cret", File.ReadAllText(f));
        var entry = s.History.Day(DateOnly.FromDateTime(DateTime.Now)).Single();
        Assert.Empty(entry.Request.Headers);
    }
}
