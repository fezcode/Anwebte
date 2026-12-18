using System.Text.Json.Nodes;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;

namespace Anwebte.Scripting.Tests;

public sealed class PipelineTests : IAsyncLifetime, IDisposable
{
    readonly TempDir _dir = new();
    EchoServer _server = null!;
    Workspace _ws = null!;
    WorkspaceStore _store = null!;
    SecretVault _vault = null!;
    LocalState _state = null!;
    CookieJar _jar = null!;
    CollectionItem _collection = null!;
    FolderItem _folder = null!;

    public async Task InitializeAsync()
    {
        _server = await EchoServer.StartAsync();
        _ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());
        _store = new WorkspaceStore(_ws, _vault);
        _state = new LocalState();
        _jar = new CookieJar();
        _collection = _store.CreateCollection("Users");
        _folder = _store.CreateFolder(_collection, "Admin");
    }

    public async Task DisposeAsync() => await _server.DisposeAsync();
    public void Dispose() => _dir.Dispose();

    SendPipeline Pipeline(IScriptEngine? scripts = null) =>
        new(scripts ?? new JintScriptEngine(), new HttpEngine(_jar, _dir.File("tmp")), _vault, _jar, _ws.Root);

    RequestItem Request(string pre = "", string test = "", string path = "/echo")
    {
        var spec = new RequestSpec { Name = "Get user", Url = _server.Url + path };
        spec.Scripts = new ScriptSet { Pre = pre, Test = test };
        return _store.CreateRequest(_folder, "Get user", spec);
    }

    SendOptions Options(EnvironmentDef? env = null, RequestItem? item = null) =>
        new(VariableScopes.Build(_ws, item ?? (WorkspaceItem)_folder, env, _state, _vault), env);

    sealed class RecordingEngine : IScriptEngine
    {
        public readonly List<string> Runs = new();
        public Task<ScriptOutcome> RunAsync(ScriptRun run, ScriptContext context, CancellationToken ct)
        {
            Runs.Add($"{run.Name} [{(context.Response is null ? "before send" : "after send")}]");
            return Task.FromResult(new ScriptOutcome(true, null, null, []));
        }
    }

    [Fact]
    public async Task Pipeline_Order()
    {
        _collection.Scripts = new ScriptSet { Pre = "c-pre", Test = "c-test" };
        _folder.Scripts = new ScriptSet { Pre = "f-pre", Test = "f-test" };
        var r = Request("r-pre", "r-test");
        var engine = new RecordingEngine();
        var outcome = await Pipeline(engine).RunAsync(r, r.Spec, Options(item: r), CancellationToken.None);
        Assert.Equal(200, outcome.Response.Status);
        Assert.Equal([
            "Collection Users / pre-request [before send]", "Folder Admin / pre-request [before send]", "Request Get user / pre-request [before send]",
            "Collection Users / test [after send]", "Folder Admin / test [after send]", "Request Get user / test [after send]"], engine.Runs);
    }

    [Fact]
    public async Task Pipeline_EmptyScripts_DoNotRun()
    {
        var engine = new RecordingEngine();
        var r = Request();
        await Pipeline(engine).RunAsync(r, r.Spec, Options(item: r), CancellationToken.None);
        Assert.Empty(engine.Runs);
    }

    [Fact]
    public async Task Pipeline_PreScriptChangesRequest()
    {
        var r = Request(pre: "pm.request.headers.add({key: 'X-Sig', value: pm.variables.get('sig')}); pm.request.url.query.add({key: 'page', value: '2'});",
            test: "pm.test('echo has header', () => pm.expect(pm.response.json().headers['x-sig']).to.equal('abc'));");
        _collection.Variables.Add(new VariableDef("sig", "abc"));
        var outcome = await Pipeline().RunAsync(r, r.Spec, Options(item: r), CancellationToken.None);
        var echo = JsonNode.Parse(outcome.Response.Body!.ReadText())!;
        Assert.Equal("abc", (string?)echo["headers"]!["x-sig"]);
        Assert.Equal("?page=2", (string?)echo["query"]);
        Assert.True(Assert.Single(outcome.Tests).Passed);
        Assert.Contains(outcome.Sent.Headers, h => h.Key == "X-Sig");
    }

    [Fact]
    public async Task Pipeline_ScriptErrors_Reported()
    {
        var r = Request(pre: "console.log('before'); null.boom;", test: "pm.test('runs', () => {}); throw new Error('test script broke');");
        var outcome = await Pipeline().RunAsync(r, r.Spec, Options(item: r), CancellationToken.None);
        Assert.Equal(200, outcome.Response.Status);
        Assert.Equal(1, _server.Hits);
        Assert.Contains(outcome.Console, c => c.Text == "before");
        Assert.Contains(outcome.Console, c => c.Level == "error" && c.Text.Contains("TypeError"));
        Assert.Contains(outcome.Tests, t => t.Name == "runs" && t.Passed);
        Assert.Contains(outcome.Tests, t => !t.Passed && t.Name.StartsWith("Script error") && t.Error!.Contains("TypeError"));
        Assert.Contains(outcome.Tests, t => !t.Passed && t.Name.StartsWith("Script error") && t.Error!.Contains("test script broke"));
    }

    [Fact]
    public async Task Pipeline_SkipRequest()
    {
        var r = Request(pre: "pm.execution.skipRequest();", test: "pm.test('never', () => {});");
        var outcome = await Pipeline().RunAsync(r, r.Spec, Options(item: r), CancellationToken.None);
        Assert.True(outcome.Skipped);
        Assert.Equal(0, _server.Hits);
        Assert.Empty(outcome.Tests);
    }

    [Fact]
    public async Task Pipeline_VariableChanges_PersistAsCurrent()
    {
        var env = _store.CreateEnvironment("Dev");
        env.Variables.Add(new VariableDef("base", "x"));
        _store.SaveEnvironment(env);
        var r = Request(test: "pm.environment.set('token', 'tok-' + 'zq9w'); pm.collectionVariables.set('n', 1); pm.globals.set('g', 'x'); pm.variables.set('local', 'y');");
        var outcome = await Pipeline().RunAsync(r, r.Spec, Options(env, r), CancellationToken.None);
        var warnings = VariablePersistence.Apply(outcome.Changes, _ws, r, env, _state, _vault);
        Assert.Empty(warnings);
        Assert.Equal("tok-zq9w", _state.Current[VariableScopes.EnvStateId(env.Slug)]["token"]);
        Assert.Equal("1", _state.Current[VariableScopes.VarsStateId(_collection.RelativePath)]["n"]);
        Assert.Equal("x", _state.Current[VariableScopes.GlobalsStateId]["g"]);
        Assert.DoesNotContain(_state.Current.Values, d => d.ContainsKey("local"));
        // A distinctive value: the workspace id is random hex and may contain short strings like "abc".
        foreach (var f in Directory.EnumerateFiles(_ws.Root, "*", SearchOption.AllDirectories)) Assert.DoesNotContain("tok-zq9w", File.ReadAllText(f));
        // The next send sees them.
        var scopes = VariableScopes.Build(_ws, r, env, _state, _vault);
        Assert.Equal("tok-zq9w", scopes.Environment["token"]);
    }

    [Fact]
    public async Task Pipeline_SecretSet_StaysInVault()
    {
        var env = _store.CreateEnvironment("Dev");
        env.Variables.Add(new VariableDef("token", "", Secret: true));
        _store.SaveEnvironment(env);
        var r = Request(test: "pm.environment.set('token', 's3cr3t' + '-value');");
        var outcome = await Pipeline().RunAsync(r, r.Spec, Options(env, r), CancellationToken.None);
        VariablePersistence.Apply(outcome.Changes, _ws, r, env, _state, _vault);
        Assert.Equal("s3cr3t-value", _vault.Get(SecretKeys.Current(VariableScopes.EnvStateId(env.Slug), "token")));
        Assert.False(_state.Current.TryGetValue(VariableScopes.EnvStateId(env.Slug), out var cur) && cur.ContainsKey("token"));
        foreach (var f in Directory.EnumerateFiles(_ws.Root, "*", SearchOption.AllDirectories)) Assert.DoesNotContain("s3cr3t-value", File.ReadAllText(f));
        Assert.Equal("s3cr3t-value", VariableScopes.Build(_ws, r, env, _state, _vault).Environment["token"]);
    }

    [Fact]
    public async Task Pipeline_EnvironmentSet_WithoutEnvironment_Warns()
    {
        var r = Request(test: "pm.environment.set('token', 'abc');");
        var outcome = await Pipeline().RunAsync(r, r.Spec, Options(item: r), CancellationToken.None);
        var warnings = VariablePersistence.Apply(outcome.Changes, _ws, r, null, _state, _vault);
        Assert.Contains("no environment", Assert.Single(warnings));
    }

    [Fact]
    public async Task Pipeline_SendRequest_UsesEngine()
    {
        var r = Request(pre: $"await pm.sendRequest('{_server.Url}/set-cookie');");
        await Pipeline().RunAsync(r, r.Spec, Options(item: r), CancellationToken.None);
        // Only the app's HttpEngine stores cookies in the workspace jar.
        Assert.Contains(_jar.All(), c => c.Name == "sid" && c.Value == "from-server");
    }

    [Fact]
    public void Pipeline_HistoryHasTests()
    {
        var history = new HistoryStore(_dir.File("history"));
        var entry = new HistoryEntry(DateTimeOffset.Now, "GET", "https://x.example", 200, 12, 3, null, new RequestSpec(), "{}",
            [new HistoryTest("ok", true), new HistoryTest("bad", false)]);
        history.Add(entry);
        var back = history.Day(DateOnly.FromDateTime(DateTime.Now)).Single();
        Assert.Equal([("ok", true), ("bad", false)], back.Tests!.Select(t => (t.Name, t.Passed)));
    }
}

public sealed class PipelineChecksTests : IAsyncLifetime, IDisposable
{
    readonly TempDir _dir = new();
    EchoServer _server = null!;

    public async Task InitializeAsync() => _server = await EchoServer.StartAsync();
    public async Task DisposeAsync() => await _server.DisposeAsync();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Assertions_ShownAsTests_AndCapturesSecretToVault()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var env = store.CreateEnvironment("Dev");
        env.Variables.Add(new VariableDef("echoed", "", Secret: true));
        store.SaveEnvironment(env);
        var spec = new RequestSpec { Name = "R", Method = "POST", Url = _server.Url + "/echo" };
        spec.Body.Mode = BodyMode.Raw;
        spec.Body.Raw = "secret-" + "body";
        spec.Scripts.Test = "pm.test('script test', () => {});";
        spec.Assertions.Add(new Assertion(AssertionSource.Status, "", AssertionOp.Equals, "200"));
        spec.Assertions.Add(new Assertion(AssertionSource.JsonPath, "$.method", AssertionOp.Equals, "GET"));
        spec.Assertions.Add(new Assertion(AssertionSource.Schema, "", AssertionOp.Equals, """{"type":"object","required":["method","body"]}"""));
        spec.Assertions.Add(new Assertion(AssertionSource.Schema, "", AssertionOp.Equals, """{"type":"object","required":["nope"]}"""));
        spec.Captures.Add(new Capture(CaptureSource.JsonPath, "$.body", "echoed", VariableScope.Environment));
        var r = store.CreateRequest(store.CreateCollection("C"), "R", spec);
        var state = new LocalState();
        var outcome = await new SendPipeline(new JintScriptEngine(), new HttpEngine(jar, _dir.File("tmp")), vault, jar, ws.Root)
            .RunAsync(r, r.Spec, new SendOptions(VariableScopes.Build(ws, r, env, state, vault), env), CancellationToken.None);
        Assert.Equal([("script test", true, "Request R / test"), ("status equals 200", true, "assertion"), ("$.method equals GET", false, "assertion"),
                ("response matches schema", true, "assertion"), ("response matches schema", false, "assertion")],
            outcome.Tests.Select(t => (t.Name, t.Passed, t.Source)));
        VariablePersistence.Apply(outcome.Changes, ws, r, env, state, vault);
        Assert.Equal("secret-body", vault.Get(SecretKeys.Current(VariableScopes.EnvStateId(env.Slug), "echoed")));
        Assert.False(state.Current.TryGetValue(VariableScopes.EnvStateId(env.Slug), out var cur) && cur.ContainsKey("echoed"));
    }
}

public sealed class TraceTests : IAsyncLifetime, IDisposable
{
    readonly TempDir _dir = new();
    EchoServer _server = null!;

    public async Task InitializeAsync() => _server = await EchoServer.StartAsync();
    public async Task DisposeAsync() => await _server.DisposeAsync();
    public void Dispose() => _dir.Dispose();

    async Task<SendOutcome> Send(Action<RequestSpec> edit)
    {
        var ws = WorkspaceStore.Create(_dir.File("ws" + Guid.NewGuid().ToString("N")[..6]), "W");
        var vault = SecretVault.Load(_dir.File(Guid.NewGuid().ToString("N") + ".bin"), new FakeProtector());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var c = store.CreateCollection("C");
        c.Variables.Add(new VariableDef("base", _server.Url));
        c.Variables.Add(new VariableDef("token", "from-collection"));
        store.SaveFolder(c);
        var spec = new RequestSpec { Name = "R", Url = "{{base}}/echo?page={{page}}" };
        spec.Params.Add(new KeyValueRow("page", "{{page}}"));
        edit(spec);
        var r = store.CreateRequest(c, "R", spec);
        var scopes = VariableScopes.Build(ws, r, null, new LocalState(), vault);
        scopes.Environment["page"] = "2";
        return await new SendPipeline(new JintScriptEngine(), new HttpEngine(jar, _dir.File("tmp")), vault, jar, ws.Root)
            .RunAsync(r, r.Spec, new SendOptions(scopes), CancellationToken.None);
    }

    [Fact]
    public async Task Trace_ResolvedSourceAndChanges()
    {
        var outcome = await Send(s =>
        {
            s.Headers.Add(new KeyValueRow("Authorization", "Bearer {{token}}"));
            s.Scripts.Pre = "// sign in\nconst t = 'abc';\npm.environment.set('token', t);";
        });
        var t = VariableTrace.For(outcome, "token", new HashSet<string>());
        Assert.Equal("abc", t.FinalValue);
        Assert.Equal(VariableScope.Environment, t.Source);
        var change = Assert.Single(t.Changes);
        Assert.Equal((VariableScope.Environment, "abc", "Request R / pre-request", 3), (change.Scope, change.Value, change.Script, change.Line));
        Assert.Equal(["header Authorization"], t.UsedIn);

        var page = VariableTrace.For(outcome, "page", new HashSet<string>());
        Assert.Equal(("2", VariableScope.Environment), (page.FinalValue, page.Source));
        Assert.Equal(["url", "param page"], page.UsedIn);
        var missing = VariableTrace.For(outcome, "nope", new HashSet<string>());
        Assert.Null(missing.FinalValue);
        Assert.Empty(missing.UsedIn);
    }

    [Fact]
    public async Task Trace_SecretMasked()
    {
        var outcome = await Send(s =>
        {
            s.Headers.Add(new KeyValueRow("X-Key", "{{token}}"));
            s.Scripts.Pre = "pm.environment.set('token', 'top' + 'secret');";
        });
        var t = VariableTrace.For(outcome, "token", new HashSet<string> { "token" });
        Assert.Equal("••••", t.FinalValue);
        Assert.Equal("••••", Assert.Single(t.Changes).Value);
        Assert.DoesNotContain(outcome.Uses, u => u.Value == "topsecret" && u.Name != "token");
    }
}
