using System.Diagnostics;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;
using Anwebte.Scripting;

namespace Anwebte.Protocols.Tests;

public sealed class StreamRunTests : IAsyncLifetime
{
    WsServer _server = null!;
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-streamrun", Guid.NewGuid().ToString("N"));

    public async Task InitializeAsync() => _server = await WsServer.StartAsync();
    public async Task DisposeAsync() { await _server.DisposeAsync(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    (CollectionRunner Runner, WorkspaceStore Store, CollectionItem C) Setup()
    {
        var ws = WorkspaceStore.Create(Path.Combine(_dir, "ws"), "W");
        var vault = SecretVault.Load(Path.Combine(_dir, "v.bin"), new PassThrough());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var engine = new HttpEngine(jar, Path.Combine(_dir, "tmp"));
        var scripts = new JintScriptEngine();
        var pipeline = new SendPipeline(scripts, engine, vault, jar, ws.Root);
        var runner = new CollectionRunner(pipeline, ws, new LocalState(), vault, streams: new StreamStepRunner(engine, scripts, vault, jar, ws.Root));
        return (runner, store, store.CreateCollection("Live"));
    }

    sealed class PassThrough : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    [Fact]
    public async Task Runner_StreamingStep_StopsOnRule()
    {
        var (runner, store, c) = Setup();
        var count = new RequestSpec { Kind = RequestKinds.WebSocket, Url = _server.Url + "/ws/echo" };
        count.Socket.Messages.AddRange([new SavedMessage("a", "one"), new SavedMessage("b", "two")]);
        count.Socket.StopAfterMessages = 3;
        var byCount = store.CreateRequest(c, "By count", count);
        var quiet = new RequestSpec { Kind = RequestKinds.WebSocket, Url = _server.Url + "/ws/echo" };
        quiet.Socket.StopAfterMessages = 50;
        quiet.Socket.TimeoutMs = 400;
        var byTime = store.CreateRequest(c, "By time", quiet);
        var closing = new RequestSpec { Kind = RequestKinds.WebSocket, Url = _server.Url + "/ws/echo" };
        closing.Socket.TimeoutMs = 10_000;
        closing.Scripts.Test = "pm.socket.close();";
        var byScript = store.CreateRequest(c, "By script", closing);
        var server = store.CreateRequest(c, "By server", new RequestSpec { Kind = RequestKinds.WebSocket, Url = _server.Url + "/ws/close" });

        var sw = Stopwatch.StartNew();
        var result = await runner.RunAsync(new RunOptions([byCount.RelativePath, byTime.RelativePath, byScript.RelativePath, server.RelativePath]), null, CancellationToken.None);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        Assert.Equal(["By count", "By time", "By script", "By server"], result.Steps.Select(s => s.Name));
        Assert.Equal("3 messages received", result.Steps[0].Reason);
        Assert.Equal("1 message received", result.Steps[1].Reason);
        Assert.All(result.Steps, s => Assert.Null(s.Error));
        Assert.Contains(result.Steps[3].Console, l => l.Text.Contains("4000"));
        lock (_server.Received) Assert.Equal(["one", "two"], _server.Received.Take(2));
    }

    [Fact]
    public async Task Runner_WebSocketStep_TestsInReport()
    {
        var (runner, store, c) = Setup();
        var spec = new RequestSpec { Kind = RequestKinds.WebSocket, Url = _server.Url + "/ws/echo" };
        spec.Socket.Messages.Add(new SavedMessage("ping", "{\"n\":1}"));
        spec.Socket.StopAfterMessages = 2;
        spec.Scripts.Test = """
            if (pm.message.json().hello) pm.test('greeted', () => pm.expect(pm.message.json().hello).to.equal('world'));
            else pm.test('echo ' + pm.message.json().n, () => pm.expect(pm.message.json().n).to.equal(2));
            pm.environment.set('last', pm.message.data);
            """;
        var r = store.CreateRequest(c, "Echo", spec);
        var result = await runner.RunAsync(new RunOptions([r.RelativePath]), null, CancellationToken.None);
        var step = result.Steps.Single();
        Assert.Equal([("greeted", true), ("echo 1", false)], step.Tests.Select(t => (t.Name, t.Passed)));
        Assert.Contains("expected 1 to equal 2", step.Tests[1].Error);
        Assert.Equal("WS", step.Method);
        Assert.False(result.Passed);
        Assert.Contains("<testsuites", JUnitReport.Write(result));
    }

    [Fact]
    public async Task Runner_StreamingStep_ConnectFailure_IsAStepError()
    {
        var (runner, store, c) = Setup();
        var r = store.CreateRequest(c, "Down", new RequestSpec { Kind = RequestKinds.WebSocket, Url = "ws://127.0.0.1:1/x" });
        var result = await runner.RunAsync(new RunOptions([r.RelativePath]), null, CancellationToken.None);
        Assert.Contains("127.0.0.1:1", result.Steps.Single().Error);
    }

    [Fact]
    public async Task Runner_StreamingStep_SilentServer_TimesOut()
    {
        // Accepts TCP and never answers the upgrade: the step's timeout must cover connecting too.
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        var accepted = new List<System.Net.Sockets.TcpClient>();
        _ = Task.Run(async () => { try { while (true) { var cl = await silent.AcceptTcpClientAsync(); lock (accepted) accepted.Add(cl); } } catch (Exception) { } });
        var (runner, store, c) = Setup();
        var spec = new RequestSpec { Kind = RequestKinds.WebSocket, Url = $"ws://127.0.0.1:{((System.Net.IPEndPoint)silent.LocalEndpoint).Port}/x" };
        spec.Socket.TimeoutMs = 500;
        var r = store.CreateRequest(c, "Silent", spec);
        var sw = Stopwatch.StartNew();
        var run = runner.RunAsync(new RunOptions([r.RelativePath]), null, CancellationToken.None);
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10))) == run;
        Assert.True(finished, "the run hung on a silent server");
        var step = (await run).Steps.Single();
        Assert.Contains("within 500 ms", step.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Runner_StreamingStep_Flood_IsBounded()
    {
        var (runner, store, c) = Setup();
        var spec = new RequestSpec { Kind = RequestKinds.WebSocket, Url = _server.Url + "/ws/flood" };
        spec.Socket.TimeoutMs = 1500;
        var r = store.CreateRequest(c, "Flood", spec);
        var step = (await runner.RunAsync(new RunOptions([r.RelativePath]), null, CancellationToken.None)).Steps.Single();
        Assert.Null(step.Error);
        Assert.True(step.Console.Count <= StreamStepRunner.MaxLoggedMessages + 5, $"{step.Console.Count} console lines");
        Assert.Contains(step.Console, l => l.Text.Contains("more messages"));
    }
}
