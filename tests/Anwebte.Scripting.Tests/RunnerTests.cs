using System.Diagnostics;
using System.Text.Json.Nodes;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;

namespace Anwebte.Scripting.Tests;

public sealed class RunnerTests : IAsyncLifetime, IDisposable
{
    readonly TempDir _dir = new();
    EchoServer _server = null!;
    Workspace _ws = null!;
    WorkspaceStore _store = null!;
    SecretVault _vault = null!;
    LocalState _state = null!;
    CookieJar _jar = null!;
    CollectionItem _c = null!;

    public async Task InitializeAsync()
    {
        _server = await EchoServer.StartAsync();
        _ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        _vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        _store = new WorkspaceStore(_ws, _vault);
        _state = new LocalState();
        _jar = new CookieJar();
        _c = _store.CreateCollection("Flow");
        _c.Variables.Add(new VariableDef("base", _server.Url));
        _store.SaveFolder(_c);
    }

    public async Task DisposeAsync() => await _server.DisposeAsync();
    public void Dispose() => _dir.Dispose();

    RequestItem Req(string name, string pre = "", string test = "", string query = "")
    {
        var spec = new RequestSpec { Name = name, Url = "{{base}}/echo?r=" + name + query };
        spec.Scripts = new ScriptSet { Pre = pre, Test = test };
        return _store.CreateRequest(_c, name, spec);
    }

    CollectionRunner Runner() => new(
        new SendPipeline(new JintScriptEngine(), new HttpEngine(_jar, _dir.File("tmp")), _vault, _jar, _ws.Root),
        _ws, _state, _vault);

    static string Sent(RunStep s) => s.Name;

    [Fact]
    public async Task Runner_OrderAndSelection()
    {
        var a = Req("A"); var b = Req("B"); var c = Req("C");
        var result = await Runner().RunAsync(new RunOptions([c.RelativePath, a.RelativePath]), null, CancellationToken.None);
        Assert.Equal(["C", "A"], result.Steps.Select(Sent));
        Assert.All(result.Steps, s => Assert.Equal(200, s.Status));
        Assert.Equal(2, _server.Hits);
        Assert.False(result.Cancelled);
    }

    [Fact]
    public async Task Runner_Iterations_DataScope()
    {
        var a = Req("A", test: "pm.test('row ' + pm.iterationData.get('user'), () => pm.expect(pm.response.json().query).to.include(pm.iterationData.get('user')));", query: "&u={{user}}");
        var data = new List<IReadOnlyDictionary<string, string>> { new Dictionary<string, string> { ["user"] = "ada" }, new Dictionary<string, string> { ["user"] = "grace" } };
        var result = await Runner().RunAsync(new RunOptions([a.RelativePath], Iterations: 3, Data: data), null, CancellationToken.None);
        Assert.Equal([0, 1, 2], result.Steps.Select(s => s.Iteration));
        Assert.Equal(["row ada", "row grace", "row grace"], result.Steps.Select(s => s.Tests.Single().Name));
        Assert.All(result.Steps, s => Assert.True(s.Tests.Single().Passed));
    }

    [Fact]
    public async Task Runner_VariablesFlowBetweenRequests()
    {
        var login = Req("Login", test: "pm.environment.set('token', 't-' + pm.info.iteration); pm.variables.set('local', 'L');");
        var me = Req("Me", test: "pm.test('token', () => pm.expect(pm.environment.get('token')).to.equal('t-0')); pm.test('local', () => pm.expect(pm.variables.get('local')).to.equal('L'));");
        var env = _store.CreateEnvironment("Dev");
        _store.SaveEnvironment(env);
        var result = await Runner().RunAsync(new RunOptions([login.RelativePath, me.RelativePath], Environment: env), null, CancellationToken.None);
        Assert.All(result.Steps[1].Tests, t => Assert.True(t.Passed, t.Error));
        Assert.Equal("t-0", _state.Current[VariableScopes.EnvStateId(env.Slug)]["token"]);
    }

    [Fact]
    public async Task Runner_KeepVariables_OffRestoresCurrentValues()
    {
        var env = _store.CreateEnvironment("Dev");
        _store.SaveEnvironment(env);
        _state.Current[VariableScopes.EnvStateId(env.Slug)] = new() { ["token"] = "before" };
        var a = Req("A", test: "pm.environment.set('token', 'during');");
        var b = Req("B", test: "pm.test('sees run value', () => pm.expect(pm.environment.get('token')).to.equal('during'));");
        var result = await Runner().RunAsync(new RunOptions([a.RelativePath, b.RelativePath], Environment: env, KeepVariableValues: false), null, CancellationToken.None);
        Assert.True(result.Steps[1].Tests.Single().Passed);
        Assert.Equal("before", _state.Current[VariableScopes.EnvStateId(env.Slug)]["token"]);
    }

    [Fact]
    public async Task Runner_SetNextRequest_Jump()
    {
        var a = Req("A", test: "postman.setNextRequest('C');");
        var b = Req("B");
        var c = Req("C");
        var result = await Runner().RunAsync(new RunOptions([a.RelativePath, b.RelativePath, c.RelativePath]), null, CancellationToken.None);
        Assert.Equal(["A", "C"], result.Steps.Select(Sent));
    }

    [Fact]
    public async Task Runner_SetNextRequest_Null_StopsIteration()
    {
        var a = Req("A", test: "pm.execution.setNextRequest(null);");
        var b = Req("B");
        var result = await Runner().RunAsync(new RunOptions([a.RelativePath, b.RelativePath], Iterations: 2), null, CancellationToken.None);
        Assert.Equal([("A", 0), ("A", 1)], result.Steps.Select(s => (s.Name, s.Iteration)));
    }

    [Fact]
    public async Task Runner_SetNextRequest_LoopBounded()
    {
        var a = Req("A", test: "postman.setNextRequest('B');");
        var b = Req("B", test: "postman.setNextRequest('A');");
        var result = await Runner().RunAsync(new RunOptions([a.RelativePath, b.RelativePath], StepLimit: 20), null, CancellationToken.None);
        Assert.Equal(20, result.Steps.Count);
        Assert.Contains("20 requests", result.StoppedReason);
    }

    [Fact]
    public async Task Runner_StopOnFailure()
    {
        var a = Req("A", test: "pm.test('fails', () => pm.expect(1).to.equal(2));");
        var b = Req("B");
        var result = await Runner().RunAsync(new RunOptions([a.RelativePath, b.RelativePath], StopOnFailure: true), null, CancellationToken.None);
        Assert.Equal(["A"], result.Steps.Select(Sent));
        Assert.Contains("failed", result.StoppedReason);
        Assert.Equal((1, 0, 1), (result.TestsTotal, result.TestsPassed, result.TestsFailed));
    }

    [Fact]
    public async Task Runner_Delay()
    {
        var a = Req("A"); var b = Req("B");
        await Runner().RunAsync(new RunOptions([a.RelativePath]), null, CancellationToken.None);
        var sw = Stopwatch.StartNew();
        await Runner().RunAsync(new RunOptions([a.RelativePath, b.RelativePath], Iterations: 2, DelayMs: 150), null, CancellationToken.None);
        Assert.True(sw.ElapsedMilliseconds >= 450, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Runner_Cancel_KeepsPartial()
    {
        var a = Req("A"); var b = Req("B", pre: "await new Promise(r => setTimeout(r, 5000));");
        using var cts = new CancellationTokenSource();
        var progress = new List<RunStep>();
        var task = Runner().RunAsync(new RunOptions([a.RelativePath, b.RelativePath]), new Progress<RunStep>(s => { lock (progress) progress.Add(s); }), cts.Token);
        await Task.Delay(800);
        cts.Cancel();
        var sw = Stopwatch.StartNew();
        var result = await task;
        Assert.True(sw.ElapsedMilliseconds < 1500);
        Assert.True(result.Cancelled);
        Assert.Equal(["A"], result.Steps.Select(Sent));
    }
}

public sealed class SnapshotRunTests : IAsyncLifetime, IDisposable
{
    readonly TempDir _dir = new();
    EchoServer _server = null!;

    public async Task InitializeAsync() => _server = await EchoServer.StartAsync();
    public async Task DisposeAsync() => await _server.DisposeAsync();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Snapshot_RunsInPipelineAndRunner()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var c = store.CreateCollection("C");
        var r = store.CreateRequest(c, "Echo", new RequestSpec { Url = _server.Url + "/echo?v=1" });
        var pipeline = new SendPipeline(new JintScriptEngine(), new HttpEngine(jar, _dir.File("tmp")), vault, jar, ws.Root, store.LoadSnapshot);

        var first = await pipeline.RunAsync(r, r.Spec, new SendOptions(new VariableScopes()), CancellationToken.None);
        Assert.Empty(first.Tests);
        store.SaveSnapshot(r, SnapshotFiles.From(first.Response, ["$.headers"]));

        var runner = new CollectionRunner(pipeline, ws, new LocalState(), vault);
        var same = await runner.RunAsync(new RunOptions([r.RelativePath]), null, CancellationToken.None);
        Assert.True(same.Steps.Single().Tests.Single().Passed, same.Steps.Single().Tests.Single().Error);

        r.Spec.Url = _server.Url + "/echo?v=2";
        var changed = await runner.RunAsync(new RunOptions([r.RelativePath]), null, CancellationToken.None);
        var t = changed.Steps.Single().Tests.Single();
        Assert.False(t.Passed);
        Assert.Contains("$.query", t.Error);
    }
}
