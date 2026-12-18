using System.Diagnostics;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Protocols.Grpc;
using Anwebte.Scripting;

namespace Anwebte.Protocols.Tests;

public sealed class GrpcMqttRunTests : IAsyncLifetime
{
    GrpcServer _grpc = null!;
    MqttBroker _mqtt = null!;
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-grpcrun", Guid.NewGuid().ToString("N"));
    static readonly string Protos = Path.Combine(AppContext.BaseDirectory, "Protos");

    public async Task InitializeAsync() { _grpc = await GrpcServer.StartAsync(); _mqtt = await MqttBroker.StartAsync(); }
    public async Task DisposeAsync() { await _grpc.DisposeAsync(); await _mqtt.DisposeAsync(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    sealed class PassThrough : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    (CollectionRunner Runner, WorkspaceStore Store, CollectionItem C) Setup()
    {
        var ws = WorkspaceStore.Create(Path.Combine(_dir, "ws"), "W");
        var vault = SecretVault.Load(Path.Combine(_dir, "v.bin"), new PassThrough());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var engine = new HttpEngine(jar, Path.Combine(_dir, "tmp"));
        var scripts = new JintScriptEngine();
        var resolver = new GrpcResolver(ws.Root);
        var pipeline = new SendPipeline(scripts, engine, vault, jar, ws.Root, null, new GrpcSender(engine, vault, ws.Root, resolver));
        var runner = new CollectionRunner(pipeline, ws, new LocalState(), vault, streams: new StreamStepRunner(engine, scripts, vault, jar, ws.Root, resolver));
        return (runner, store, store.CreateCollection("Live"));
    }

    RequestSpec Grpc(string method, string body = "", string? url = null)
    {
        var spec = new RequestSpec { Kind = RequestKinds.Grpc, Url = url ?? _grpc.Url };
        spec.Grpc.Service = "shop.Catalog";
        spec.Grpc.Method = method;
        spec.Body = new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = body };
        return spec;
    }

    [Fact]
    public async Task Runner_GrpcUnaryStep_TestsAndStatus()
    {
        var (runner, store, c) = Setup();
        var ok = Grpc("GetItem", "{ \"id\": 3 }");
        ok.Scripts.Test = "pm.test('ok', () => pm.expect(pm.response.code).to.equal(0)); pm.test('name', () => pm.expect(pm.response.json().name).to.equal('item 3'));";
        var a = store.CreateRequest(c, "Get", ok);
        var b = store.CreateRequest(c, "Fail", Grpc("Fail", "{ \"code\": 5, \"message\": \"gone\" }"));
        var result = await runner.RunAsync(new RunOptions([a.RelativePath, b.RelativePath]), null, CancellationToken.None);
        Assert.Equal(("gRPC", 0, "OK"), (result.Steps[0].Method, result.Steps[0].Status, result.Steps[0].Reason));
        Assert.Null(result.Steps[0].Error);
        Assert.All(result.Steps[0].Tests, t => Assert.True(t.Passed, t.Error));
        Assert.Equal(2, result.Steps[0].Tests.Count);
        Assert.Equal(5, result.Steps[1].Status);
        Assert.Contains("NOT_FOUND 5", result.Steps[1].Error);
        Assert.Contains("gone", result.Steps[1].Error);
        Assert.Equal(1, result.RequestsFailed);
        Assert.Contains("<testcase", JUnitReport.Write(result));
    }

    [Fact]
    public async Task Runner_GrpcAndMqttSteps_StopOnRule()
    {
        var (runner, store, c) = Setup();
        var list = store.CreateRequest(c, "List", Grpc("ListItems", "{ \"count\": 3 }"));
        var chatSpec = Grpc("Chat");
        chatSpec.Socket.Messages.AddRange([new SavedMessage("a", "{ \"text\": \"one\" }"), new SavedMessage("b", "{ \"text\": \"two\" }")]);
        chatSpec.Scripts.Test = "pm.test('echo', () => pm.expect(pm.message.json().text).to.match(/^echo: /));";
        var chat = store.CreateRequest(c, "Chat", chatSpec);
        var addSpec = Grpc("AddItems");
        addSpec.Socket.Messages.AddRange([new SavedMessage("a", "{ \"name\": \"x\" }"), new SavedMessage("b", "{ \"name\": \"y\" }")]);
        var add = store.CreateRequest(c, "Add", addSpec);
        var mq = new RequestSpec { Kind = RequestKinds.Mqtt, Url = $"mqtt://127.0.0.1:{_mqtt.Port}" };
        mq.Mqtt.Subscriptions.Add(new MqttSubscription("run/#"));
        mq.Socket.Messages.Add(new SavedMessage("ping", "x", "text", "run/a"));
        mq.Socket.StopAfterMessages = 1;
        mq.Scripts.Test = "pm.test('topic', () => pm.expect(pm.message.event).to.equal('run/a'));";
        var mqtt = store.CreateRequest(c, "Mqtt", mq);

        // A server that accepts and never answers: the step ends at its timeout. Types from the .proto files (no reflection).
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        _ = Task.Run(async () => { var held = new List<System.Net.Sockets.TcpClient>(); try { while (true) held.Add(await silent.AcceptTcpClientAsync()); } catch (Exception) { } });
        var quietSpec = Grpc("ListItems", "{}", $"http://127.0.0.1:{((System.Net.IPEndPoint)silent.LocalEndpoint).Port}");
        quietSpec.Grpc.ProtoFiles.Add(Path.Combine(Protos, "shop", "catalog.proto"));
        quietSpec.Grpc.ImportDirs.Add(Protos);
        quietSpec.Grpc.UseReflection = false;
        quietSpec.Socket.TimeoutMs = 500;
        var quiet = store.CreateRequest(c, "Quiet", quietSpec);

        var sw = Stopwatch.StartNew();
        var result = await runner.RunAsync(new RunOptions([list.RelativePath, chat.RelativePath, add.RelativePath, mqtt.RelativePath, quiet.RelativePath]), null, CancellationToken.None);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), $"took {sw.Elapsed}");
        var s = result.Steps;
        Assert.Equal(["List", "Chat", "Add", "Mqtt", "Quiet"], s.Select(x => x.Name));
        Assert.Equal(("gRPC", 0, "3 messages received"), (s[0].Method, s[0].Status, s[0].Reason));
        Assert.Equal("2 messages received", s[1].Reason);
        Assert.Equal(2, s[1].Tests.Count(t => t.Passed));
        Assert.Equal("1 message received", s[2].Reason);
        Assert.Contains(s[2].Console, l => l.Text.Contains("\"count\":2"));
        Assert.Equal(("MQTT", "1 message received"), (s[3].Method, s[3].Reason));
        Assert.True(Assert.Single(s[3].Tests).Passed);
        Assert.All(s.Take(4), x => Assert.Null(x.Error));
        Assert.NotNull(s[4].Error);
    }

    [Fact]
    public async Task Runner_GrpcStream_StoppedByRule_Passes()
    {
        var (runner, store, c) = Setup();
        var spec = Grpc("ListItems", "{ \"count\": 50, \"delayMs\": 50 }");
        spec.Socket.StopAfterMessages = 2;
        var r = store.CreateRequest(c, "Two of many", spec);
        var step = (await runner.RunAsync(new RunOptions([r.RelativePath]), null, CancellationToken.None)).Steps.Single();
        Assert.Equal("2 messages received", step.Reason);
        Assert.Null(step.Error);
    }

    [Fact]
    public async Task Runner_GrpcUnary_DefaultDeadline()
    {
        // A unary call to a server that never answers ends at the engine's default timeout, like HTTP.
        var ws = WorkspaceStore.Create(Path.Combine(_dir, "ws2"), "W");
        var vault = SecretVault.Load(Path.Combine(_dir, "v2.bin"), new PassThrough());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var engine = new HttpEngine(jar, Path.Combine(_dir, "tmp2")) { DefaultTimeoutMs = 600 };
        var resolver = new GrpcResolver(ws.Root);
        var pipeline = new SendPipeline(new JintScriptEngine(), engine, vault, jar, ws.Root, null, new GrpcSender(engine, vault, ws.Root, resolver));
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        _ = Task.Run(async () => { var held = new List<System.Net.Sockets.TcpClient>(); try { while (true) held.Add(await silent.AcceptTcpClientAsync()); } catch (Exception) { } });
        var protos = Path.Combine(ws.Root, "protos");
        foreach (var f in Directory.GetFiles(Protos, "*.proto", SearchOption.AllDirectories))
        {
            var t = Path.Combine(protos, Path.GetRelativePath(Protos, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t);
        }
        var spec = Grpc("GetItem", "{}", $"http://127.0.0.1:{((System.Net.IPEndPoint)silent.LocalEndpoint).Port}");
        spec.Grpc.ProtoFiles.Add("protos/shop/catalog.proto");
        spec.Grpc.ImportDirs.Add("protos");
        var item = store.CreateRequest(store.CreateCollection("C"), "Get", spec);
        var sw = Stopwatch.StartNew();
        var outcome = await pipeline.RunAsync(item, item.Spec, new SendOptions(new Core.Variables.VariableScopes()), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(4, outcome.Response.Status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Grpc_ProtoPaths_StayInPlace()
    {
        var root = Path.Combine(_dir, "ws3");
        WorkspaceStore.Create(root, "W");
        var outside = Path.Combine(_dir, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.proto"), "syntax = \"proto3\"; package s; message Secret { string x = 1; }");
        Directory.CreateDirectory(Path.Combine(root, "protos"));
        File.WriteAllText(Path.Combine(root, "protos", "a.proto"), "syntax = \"proto3\"; package a; import \"../../outside/secret.proto\"; service S { rpc M (s.Secret) returns (s.Secret); }");
        var resolver = new GrpcResolver(root);
        var target = new GrpcTarget(new Uri("http://127.0.0.1:1"), [], new HttpMessageInvoker(new SocketsHttpHandler()));
        async Task<string> Fails(RequestSpec spec) => (await Assert.ThrowsAsync<ProtoException>(() => resolver.LoadAsync(spec, target, CancellationToken.None))).Message;
        RequestSpec With(string file, params string[] dirs) { var s = Grpc("M"); s.Grpc.ProtoFiles.Add(file); s.Grpc.ImportDirs.AddRange(dirs); return s; }

        Assert.Contains("outside the workspace", await Fails(With(@"\\attacker.example\share\x.proto")));
        Assert.Contains("outside the workspace", await Fails(With(Path.Combine(outside, "secret.proto"))));
        Assert.Contains("outside the workspace", await Fails(With("protos/a.proto", outside)));
        // An import that climbs out of the workspace is not read.
        Assert.Contains("secret.proto", await Fails(With("protos/a.proto", "protos")));
        // A file the user picked on this machine is allowed.
        resolver.Allow(Path.Combine(outside, "secret.proto"));
        Assert.NotNull(await resolver.LoadAsync(With(Path.Combine(outside, "secret.proto")), target, CancellationToken.None));
    }
}
