using System.Xml.Linq;
using Anwebte.Cli;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Cli.Tests;

public sealed class CliTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-tests", Guid.NewGuid().ToString("N"));
    WebApplication _app = null!;
    string _url = "";
    string _root = "";

    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.Map("/echo", (HttpContext c) => Results.Json(new { auth = c.Request.Headers.Authorization.ToString(), q = c.Request.QueryString.Value }));
        await _app.StartAsync();
        _url = _app.Urls.First();

        Directory.CreateDirectory(_dir);
        _root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(_root, "Demo");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        var env = store.CreateEnvironment("CI");
        env.Variables.Add(new VariableDef("base", _url));
        env.Variables.Add(new VariableDef("token", "", Secret: true));
        store.SaveEnvironment(env);
        var c = store.CreateCollection("Users API");
        var ok = new RequestSpec { Url = "{{base}}/echo?u={{user}}" };
        ok.Headers.Add(new KeyValueRow("Authorization", "Bearer {{token}}"));
        ok.Scripts.Test = "pm.test('status 200', () => pm.response.to.have.status(200)); pm.test('auth echoed', () => pm.expect(pm.response.json().auth).to.equal('Bearer ' + pm.environment.get('token')));";
        store.CreateRequest(c, "Echo", ok);
        var folder = store.CreateFolder(c, "Broken");
        var bad = new RequestSpec { Url = "{{base}}/echo" };
        bad.Scripts.Test = "pm.test('compares the token', () => pm.expect(pm.response.json().auth).to.equal('Bearer x' + pm.environment.get('token')));";
        store.CreateRequest(folder, "Fails", bad);
        Directory.CreateDirectory(Path.Combine(_root, "data"));
        File.WriteAllText(Path.Combine(_root, "data", "users.csv"), "user\nada\ngrace\n");
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    (int Code, string Out, string Err) Run(Dictionary<string, string>? env, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = Program.Run(args, o, e, env ?? new Dictionary<string, string>()).GetAwaiter().GetResult();
        return (code, o.ToString(), e.ToString());
    }

    static Dictionary<string, string> Secret(string value) => new() { ["ANWEBTE_SECRET_TOKEN"] = value };

    /// <summary>A flow: Start → Echo (who from the value, the secret token as a header) → If 200 → Output; a broken Evaluate on the side when asked.</summary>
    void WriteFlow(string name, bool broken, bool twoOutputs = false)
    {
        var ws = WorkspaceStore.Open(_root);
        var echo = ws.AllItems().OfType<RequestItem>().Single(r => r.Name == "Echo");
        var flow = new Anwebte.Core.Flows.FlowDef { Name = name };
        flow.Nodes.Add(new() { Id = "start", Kind = Anwebte.Core.Flows.FlowNodeKind.Start, Title = "Start", Expression = "{ \"user\": \"ada\" }" });
        var call = new Anwebte.Core.Flows.FlowNode { Id = "echo", Kind = Anwebte.Core.Flows.FlowNodeKind.Request, Title = "Echo", Request = echo.RelativePath };
        call.Inputs["user"] = "value.user";
        flow.Nodes.Add(call);
        flow.Nodes.Add(new() { Id = "ok", Kind = Anwebte.Core.Flows.FlowNodeKind.If, Title = "Status 200?", Expression = "value.status === 200" });
        flow.Nodes.Add(new() { Id = "out", Kind = Anwebte.Core.Flows.FlowNodeKind.Output, Title = twoOutputs ? "Output" : "Echoed" });
        flow.Edges.AddRange([new("start", "out", "echo"), new("echo", "success", "ok"), new("ok", "true", "out")]);
        if (twoOutputs)
        {
            flow.Nodes.Add(new() { Id = "out2", Kind = Anwebte.Core.Flows.FlowNodeKind.Output, Title = "Output" });
            flow.Edges.Add(new("start", "out", "out2"));
        }
        if (broken)
        {
            flow.Nodes.Add(new() { Id = "bad", Kind = Anwebte.Core.Flows.FlowNodeKind.Evaluate, Title = "Broken", Expression = "value.nope.deeper" });
            flow.Edges.Add(new("start", "out", "bad"));
        }
        new Anwebte.Core.Flows.FlowFiles(_root).Save(flow);
    }

    [Fact]
    public void Cli_Flow()
    {
        WriteFlow("Echo chain", broken: false);
        WriteFlow("Echo broken", broken: true);
        var (code, output, err) = Run(Secret("t0k-flow"), "flow", _root, "--flow", "Echo chain", "--environment", "CI");
        Assert.True(code == 0, output + err);
        Assert.Contains("Echo chain", output);
        Assert.Contains("Status 200?", output);
        Assert.Contains("Echoed", output);
        Assert.Contains("?u=ada", output);
        Assert.Contains("4 steps", output);

        // A step that fails makes the exit code 1; the slug finds the flow too.
        var (code2, output2, _) = Run(Secret("t0k-flow"), "flow", _root, "--flow", "echo-broken", "--environment", "CI");
        Assert.Equal(1, code2);
        Assert.Contains("nope", output2);
        Assert.Contains("1 failed", output2);

        // A flow that is not there lists the ones that are.
        var (code3, _, err3) = Run(null, "flow", _root, "--flow", "Nope");
        Assert.Equal(2, code3);
        Assert.Contains("Echo chain", err3);
        var (code4, _, err4) = Run(null, "flow", _root);
        Assert.Equal(2, code4);
        Assert.Contains("--flow", err4);

        // --json writes the result.
        var json = Path.Combine(_dir, "flow.json");
        var (code5, _, _) = Run(Secret("t0k-flow"), "flow", _root, "--flow", "Echo chain", "--environment", "CI", "--json", json);
        Assert.Equal(0, code5);
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(json))!;
        Assert.True(doc["passed"]!.GetValue<bool>());
        Assert.Equal(4, doc["steps"]!.AsArray().Count);
        Assert.Contains("?u=ada", doc["outputs"]!["Echoed"]!.ToJsonString());
    }

    [Fact]
    public void Cli_Flow_Masks()
    {
        WriteFlow("Echo chain", broken: false);
        var json = Path.Combine(_dir, "masked.json");
        // A token with characters JSON escapes (+, &, ') must be masked in every form.
        const string token = "s3cret+flow&t0ken'x";
        var (code, output, err) = Run(Secret(token), "flow", _root, "--flow", "Echo chain", "--environment", "CI", "--json", json);
        Assert.True(code == 0, output + err);
        // The echo puts the Authorization header (with the token) in the output: it is masked on screen and in the file.
        Assert.Contains("Bearer", output);
        foreach (var leak in new[] { "s3cret", "flow&t0ken", "t0ken" })
        {
            Assert.DoesNotContain(leak, output);
            Assert.DoesNotContain(leak, File.ReadAllText(json));
        }

        // Two Output nodes with the same title both reach the report.
        WriteFlow("Twins", broken: false, twoOutputs: true);
        var twins = Path.Combine(_dir, "twins.json");
        Run(Secret(token), "flow", _root, "--flow", "Twins", "--environment", "CI", "--json", twins);
        Assert.Equal(2, System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(twins))!["outputs"]!.AsObject().Count);
    }

    [Fact]
    public void Cli_RunPasses_Exit0()
    {
        var (code, output, err) = Run(Secret("s3cret-token-1"), "run", _root, "--collection", "Users API", "--folder", "", "--environment", "CI", "--exclude-folder", "Broken");
        Assert.True(code == 0, output + err);
        Assert.Contains("Echo", output);
        Assert.Contains("2 of 2 tests passed", output);
    }

    [Fact]
    public void Cli_TestFails_Exit1()
    {
        var (code, output, _) = Run(Secret("s3cret-token-1"), "run", _root, "--collection", "users-api", "--environment", "CI");
        Assert.Equal(1, code);
        Assert.Contains("FAIL", output);
        Assert.Contains("compares the token", output);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("run", "C:/nowhere/at/all", "--collection", "x")]
    [InlineData("frobnicate")]
    [InlineData("run", "WS", "--collection", "No such collection")]
    [InlineData("run", "WS", "--collection", "Users API", "--iterations", "many")]
    [InlineData("run", "WS", "--collection", "Users API", "--data", "missing.csv")]
    public void Cli_BadWorkspace_Exit2(params string[] args)
    {
        var (code, _, err) = Run(null, args.Select(a => a == "WS" ? _root : a).ToArray());
        Assert.Equal(2, code);
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Fact]
    public void Cli_SecretsFromEnvAndFile()
    {
        var file = Path.Combine(_dir, "secrets.piml");
        File.WriteAllText(file, "(secrets)\n  (token) from-file-token\n");
        var (code, output, err) = Run(null, "run", _root, "--collection", "Users API", "--environment", "CI", "--folder", "", "--exclude-folder", "Broken", "--secrets", file);
        Assert.True(code == 0, output + err);
        var (code2, output2, err2) = Run(Secret("from-env-token"), "run", _root, "--collection", "Users API", "--environment", "CI", "--exclude-folder", "Broken", "--data", "users.csv");
        Assert.True(code2 == 0, output2 + err2);
        Assert.Contains("iteration 2", output2);
    }

    [Fact]
    public void Cli_MasksSecretsInOutput()
    {
        var outDir = Path.Combine(_dir, "reports-mask");
        var (code, output, err) = Run(Secret("s3cret-token-1"), "run", _root, "--collection", "Users API", "--environment", "CI", "--verbose",
            "--reporters", "cli,json,junit,html", "--out", outDir);
        Assert.Equal(1, code);
        Assert.DoesNotContain("s3cret-token-1", output + err);
        Assert.Contains("••••", output);
        foreach (var f in Directory.GetFiles(outDir)) Assert.DoesNotContain("s3cret-token-1", File.ReadAllText(f));
    }

    [Fact]
    public void Cli_WritesReports()
    {
        var outDir = Path.Combine(_dir, "reports");
        var (code, _, _) = Run(Secret("t"), "run", _root, "--collection", "Users API", "--environment", "CI", "--reporters", "json,junit,html", "--out", outDir);
        Assert.Equal(1, code);
        var files = Directory.GetFiles(outDir).Select(Path.GetExtension).OrderBy(x => x).ToList();
        Assert.Equal([".html", ".json", ".xml"], files);
        var junit = XDocument.Load(Directory.GetFiles(outDir, "*.xml").Single());
        Assert.Equal(2, junit.Root!.Elements("testsuite").Count());
    }

    [Fact]
    public void Cli_HelpAndVersion()
    {
        var (code, output, _) = Run(null, "--help");
        Assert.Equal(0, code);
        Assert.Contains("anwebte-cli run <workspace>", output);
        var (vcode, voutput, _) = Run(null, "--version");
        Assert.Equal(0, vcode);
        Assert.Matches(@"^\d+\.\d+\.\d+", voutput.Trim());
    }
}

public sealed class CliSnapshotTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-snap", Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public async Task Snapshot_RunsInCli()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = b.Build();
        app.Map("/v", () => Results.Json(new { version = 2 }));
        await app.StartAsync();
        var root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(root, "W");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new PassThrough()));
        var r = store.CreateRequest(store.CreateCollection("API"), "Version", new RequestSpec { Url = app.Urls.First() + "/v" });
        store.SaveSnapshot(r, new Anwebte.Core.Run.Snapshot { Status = 200, ContentType = "application/json", Language = "json", Body = """{"version":1}""" });
        var o = new StringWriter();
        var code = await Program.Run(["run", root, "--collection", "API"], o, new StringWriter(), new Dictionary<string, string>());
        Assert.Equal(1, code);
        Assert.Contains("FAIL  response matches snapshot", o.ToString());
        Assert.Contains("$.version: was 1, now 2", o.ToString());
    }

    sealed class PassThrough : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }
}

public sealed class CliReviewFixTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-fix", Guid.NewGuid().ToString("N"));
    WebApplication _app = null!;
    string _root = "";
    const string Secret = "a+b=/\"\\'&ä secret";

    sealed class PassThrough : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.Map("/echo", (HttpContext c) => Results.Json(new { auth = c.Request.Headers.Authorization.ToString(), q = c.Request.QueryString.Value }));
        await _app.StartAsync();
        Directory.CreateDirectory(_dir);
        _root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(_root, "W");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new PassThrough()));
        var env = store.CreateEnvironment("CI");
        env.Variables.Add(new VariableDef("key", "", Secret: true));
        env.Variables.Add(new VariableDef("later", "", Secret: true));
        store.SaveEnvironment(env);
        var spec = new RequestSpec { Url = _app.Urls.First() + "/echo" };
        spec.Params.Add(new KeyValueRow("key", "{{key}}"));
        spec.Url += "?key={{key}}";
        spec.Auth.Type = "basic";
        spec.Auth.Fields["username"] = "user";
        spec.Auth.Fields["password"] = "{{key}}";
        spec.Scripts.Test = """
            pm.environment.set('later', 'runtime-' + 'secret-value');
            console.log('later is', pm.environment.get('later'));
            pm.test('echo', () => pm.expect(pm.response.json().auth + ' ' + pm.response.json().q).to.equal('nothing'));
            """;
        store.CreateRequest(store.CreateCollection("API"), "Echo", spec);
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Cli_IsNotNamedLikeTheApp() =>
        Assert.False(string.Equals("Anwebte", typeof(Program).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task Cli_MasksEncodedAndRuntimeSecrets()
    {
        var outDir = Path.Combine(_dir, "out");
        var o = new StringWriter();
        var code = await Program.Run(["run", _root, "--collection", "API", "--environment", "CI", "--verbose", "--reporters", "cli,json,junit,html", "--out", outDir],
            o, new StringWriter(), new Dictionary<string, string> { ["ANWEBTE_SECRET_KEY"] = Secret });
        Assert.Equal(1, code);
        var texts = Directory.GetFiles(outDir).Select(File.ReadAllText).Append(o.ToString()).ToList();
        var b64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("user:" + Secret));
        foreach (var text in texts)
        {
            Assert.DoesNotContain(Secret, text);
            Assert.DoesNotContain(Uri.EscapeDataString(Secret), text);
            Assert.DoesNotContain(Anwebte.Core.Http.RequestPreparer.Escape(Secret), text);
            Assert.DoesNotContain(b64, text);
            Assert.DoesNotContain("runtime-secret-value", text);
        }
        Assert.Contains("later is ••••", o.ToString());
    }
}

public sealed class CliStreamTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-tests", Guid.NewGuid().ToString("N"));
    WebApplication _app = null!;

    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.UseWebSockets();
        _app.Map("/ws", async (HttpContext c) =>
        {
            using var s = await c.WebSockets.AcceptWebSocketAsync();
            var buf = new byte[4096];
            while (true)
            {
                var r = await s.ReceiveAsync(buf, CancellationToken.None);
                if (r.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) { await s.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); return; }
                await s.SendAsync(buf.AsMemory(0, r.Count), System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
            }
        });
        await _app.StartAsync();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Cli_RunsWebSocketStep()
    {
        var root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(root, "Demo");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        var c = store.CreateCollection("Live");
        var spec = new RequestSpec { Kind = RequestKinds.WebSocket, Url = _app.Urls.First().Replace("http://", "ws://") + "/ws" };
        spec.Socket.Messages.Add(new SavedMessage("ping", "ping-1"));
        spec.Socket.StopAfterMessages = 1;
        spec.Scripts.Test = "pm.test('echoed', () => pm.expect(pm.message.data).to.equal('ping-1'));";
        store.CreateRequest(c, "Echo socket", spec);
        var outDir = Path.Combine(_dir, "out");

        var o = new StringWriter();
        var e = new StringWriter();
        var code = Program.Run(["run", root, "--collection", "Live", "--reporters", "cli,junit", "--out", outDir], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult();

        Assert.True(code == 0, o.ToString() + e);
        Assert.Contains("Echo socket", o.ToString());
        Assert.Contains("1 message received", o.ToString());
        Assert.Contains("1 of 1 tests passed", o.ToString());
        Assert.Contains("echoed", File.ReadAllText(Directory.GetFiles(outDir, "*.xml").Single()));
    }
}

public sealed class CliGrpcTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-tests", Guid.NewGuid().ToString("N"));
    Anwebte.Protocols.Tests.GrpcServer _server = null!;

    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    public async Task InitializeAsync() => _server = await Anwebte.Protocols.Tests.GrpcServer.StartAsync();
    public async Task DisposeAsync() => await _server.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Cli_RunsGrpcStep()
    {
        var root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(root, "Demo");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        var c = store.CreateCollection("Shop");
        var get = new RequestSpec { Kind = RequestKinds.Grpc, Url = _server.Url.Replace("http://", "grpc://") };
        get.Grpc.Service = "shop.Catalog";
        get.Grpc.Method = "GetItem";
        get.Body = new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = "{ \"id\": 4 }" };
        get.Scripts.Test = "pm.test('item 4', () => pm.expect(pm.response.json().name).to.equal('item 4'));";
        store.CreateRequest(c, "Get item", get);
        var list = new RequestSpec { Kind = RequestKinds.Grpc, Url = _server.Url };
        list.Grpc.Service = "shop.Catalog";
        list.Grpc.Method = "ListItems";
        list.Body = new RequestBody { Mode = BodyMode.Raw, Raw = "{ \"count\": 2 }" };
        store.CreateRequest(c, "List items", list);

        var o = new StringWriter();
        var e = new StringWriter();
        var code = Program.Run(["run", root, "--collection", "Shop"], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult();
        Assert.True(code == 0, o.ToString() + e);
        Assert.Contains("1 of 1 tests passed", o.ToString());
        Assert.Contains("2 messages received", o.ToString());
    }
}

public sealed class CliContractTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-tests", Guid.NewGuid().ToString("N"));
    WebApplication _app = null!;

    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.Map("/users/{id}", (string id) => Results.Json(new { id, name = 42 }));
        await _app.StartAsync();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Contract_Runner_And_Cli()
    {
        var root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(root, "Demo");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        var api = Path.Combine(root, "api.yaml");
        File.WriteAllText(api, $$"""
            openapi: 3.0.0
            info: { title: Users, version: '1' }
            servers: [{ url: '{{_app.Urls.First()}}' }]
            paths:
              /users/{id}:
                get:
                  operationId: getUser
                  parameters: [{ name: id, in: path, required: true, schema: { type: string, example: '7' } }]
                  responses:
                    '200':
                      description: a user
                      content:
                        application/json:
                          schema:
                            type: object
                            required: [id, name]
                            properties: { id: { type: string }, name: { type: string } }
            """);
        Anwebte.Core.Interop.Importers.ImportFile(api, store);

        var o = new StringWriter();
        var e = new StringWriter();
        var code = Program.Run(["run", root, "--collection", "Users"], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult();
        // name is 42, not a string: the contract test fails the run.
        Assert.True(code == 1, o.ToString() + e);
        Assert.Contains("Contract: 200 from GET /users/{id}", o.ToString());
        Assert.Contains("name", o.ToString());
    }
}

public sealed class CliDocsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-tests", Guid.NewGuid().ToString("N"));
    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Cli_Docs()
    {
        var root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(root, "Demo");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        var c = store.CreateCollection("Users API");
        store.CreateRequest(c, "List users", new RequestSpec { Url = "https://api.example/users" });
        var outFile = Path.Combine(_dir, "docs", "users.html");
        var o = new StringWriter();
        var e = new StringWriter();
        var code = Program.Run(["docs", root, "--collection", "Users API", "--out", outFile], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult();
        Assert.True(code == 0, o.ToString() + e);
        Assert.Contains("List users", File.ReadAllText(outFile));
        Assert.Contains(outFile, o.ToString());
        Assert.Equal(2, Program.Run(["docs", root, "--collection", "Nope", "--out", outFile], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult());
    }
}

public sealed class CliMockTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-tests", Guid.NewGuid().ToString("N"));
    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public async Task Cli_Mock_Serves()
    {
        var root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(root, "Demo");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        var r = store.CreateRequest(store.CreateCollection("Pets"), "List", new RequestSpec { Url = "{{baseUrl}}/pets" });
        store.SaveExample(r, new ExampleSpec { Name = "two", Status = 200, Body = "[1,2]", Language = "json" });
        int port;
        using (var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) { l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; }
        using var cts = new CancellationTokenSource();
        var o = new StringWriter();
        var e = new StringWriter();
        var run = Program.Run(["mock", root, "--collection", "Pets", "--port", port.ToString()], TextWriter.Synchronized(o), e, new Dictionary<string, string>(), cts.Token);
        using var http = new HttpClient();
        string? body = null;
        for (var i = 0; i < 100 && body is null; i++)
        {
            try { body = await http.GetStringAsync($"http://127.0.0.1:{port}/pets"); }
            catch (HttpRequestException) { await Task.Delay(50); }
        }
        Assert.Equal("[1,2]", body);
        cts.Cancel();
        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("GET /pets -> 200", o.ToString());
    }
}

public sealed class CliPerfTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-cli-tests", Guid.NewGuid().ToString("N"));
    WebApplication _app = null!;
    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.Map("/ok", () => Results.Text("ok"));
        _app.Map("/fail", () => Results.StatusCode(503));
        await _app.StartAsync();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Cli_Perf()
    {
        var root = Path.Combine(_dir, "ws");
        var ws = WorkspaceStore.Create(root, "Demo");
        var store = new WorkspaceStore(ws, SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        store.CreateRequest(store.CreateCollection("Load"), "ok", new RequestSpec { Url = _app.Urls.First() + "/ok" });
        store.CreateRequest(store.CreateCollection("Bad"), "fail", new RequestSpec { Url = _app.Urls.First() + "/fail" });
        var report = Path.Combine(_dir, "perf.html");
        var o = new StringWriter();
        var e = new StringWriter();
        var code = Program.Run(["perf", root, "--collection", "Load", "--users", "3", "--duration", "1500ms", "--report", report], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult();
        Assert.True(code == 0, o.ToString() + e);
        Assert.Contains("3 users", o.ToString());
        Assert.Contains("0 errors", o.ToString());
        Assert.Contains("<svg", File.ReadAllText(report));
        Assert.Equal(1, Program.Run(["perf", root, "--collection", "Bad", "--users", "1", "--duration", "1s"], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult());
        Assert.Equal(2, Program.Run(["perf", root, "--collection", "Load", "--duration", "soon"], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult());
        // Streaming requests are not load tested (as in the app): a WebSocket to nowhere does not fail the run.
        var mixed = store.CreateCollection("Mixed");
        store.CreateRequest(mixed, "ok", new RequestSpec { Url = _app.Urls.First() + "/ok" });
        store.CreateRequest(mixed, "socket", new RequestSpec { Kind = RequestKinds.WebSocket, Url = "ws://127.0.0.1:1/x" });
        Assert.Equal(0, Program.Run(["perf", root, "--collection", "Mixed", "--users", "1", "--duration", "1s"], o, e, new Dictionary<string, string>()).GetAwaiter().GetResult());
    }
}
