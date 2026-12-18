using System.Diagnostics;
using System.Text.Json.Nodes;
using Anwebte.Core.Flows;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Scripting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Protocols.Tests;

public sealed class FlowRunnerTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-flows", Guid.NewGuid().ToString("N"));
    WebApplication _app = null!;
    string _url = "";
    sealed class PassThrough : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.MapPost("/login", async (HttpContext c) =>
        {
            var body = await JsonNode.ParseAsync(c.Request.Body);
            return body?["user"]?.GetValue<string>() == "ada" ? Results.Json(new { token = "t-ada-42" }) : Results.Json(new { error = "who?" }, statusCode: 401);
        });
        _app.MapGet("/orders", (HttpContext c) => c.Request.Headers.Authorization == "Bearer t-ada-42"
            ? Results.Json(new[] { new { id = 1, item = "book" }, new { id = 2, item = "pen" } }) : Results.StatusCode(403));
        _app.MapGet("/orders/{id}", (int id) => Results.Json(new { id, shipped = id == 1 }));
        _app.MapGet("/say/{v}", (string v) => Results.Text(v));
        await _app.StartAsync();
        _url = _app.Urls.First();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    (FlowRunner Runner, WorkspaceStore Store, CollectionItem C) Setup()
    {
        var ws = WorkspaceStore.Create(Path.Combine(_dir, "ws" + Guid.NewGuid().ToString("N")[..6]), "W");
        var vault = SecretVault.Load(Path.Combine(_dir, "v" + Guid.NewGuid().ToString("N")[..6] + ".bin"), new PassThrough());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var scripts = new JintScriptEngine();
        var pipeline = new SendPipeline(scripts, new HttpEngine(jar, Path.Combine(_dir, "tmp")), vault, jar, ws.Root);
        var c = store.CreateCollection("Shop");
        c.Variables.Add(new VariableDef("base", _url));
        store.SaveFolder(c);
        store.CreateRequest(c, "Login", new RequestSpec { Method = "POST", Url = "{{base}}/login",
            Body = new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = "{ \"user\": \"{{user}}\" }" } });
        var orders = new RequestSpec { Url = "{{base}}/orders" };
        orders.Headers.Add(new KeyValueRow("Authorization", "Bearer {{token}}"));
        store.CreateRequest(c, "Orders", orders);
        store.CreateRequest(c, "Order", new RequestSpec { Url = "{{base}}/orders/{{id}}" });
        return (new FlowRunner(pipeline, scripts, ws, new LocalState(), vault), store, c);
    }

    static string PathOf(CollectionItem c, string name) => c.Children.OfType<RequestItem>().Single(r => r.Name == name).RelativePath;

    static FlowNode N(string id, FlowNodeKind kind, string? expr = null) => new() { Id = id, Kind = kind, Title = id, Expression = expr ?? "" };

    [Fact]
    public async Task Flow_Chain_PassesValues()
    {
        var (runner, _, c) = Setup();
        var f = new FlowDef { Name = "chain" };
        f.Nodes.Add(N("start", FlowNodeKind.Start, "{ \"user\": \"ada\" }"));
        var login = N("login", FlowNodeKind.Request); login.Request = PathOf(c, "Login"); login.Inputs["user"] = "value.user";
        var orders = N("orders", FlowNodeKind.Request); orders.Request = PathOf(c, "Orders"); orders.Inputs["token"] = "value.body.token";
        f.Nodes.AddRange([login, orders, N("out", FlowNodeKind.Output), N("denied", FlowNodeKind.Output)]);
        f.Edges.AddRange([new("start", "out", "login"), new("login", "success", "orders"), new("orders", "success", "out"), new("login", "fail", "denied")]);
        var result = await runner.RunAsync(f, new FlowRunOptions(), null, CancellationToken.None);
        Assert.True(result.Passed, result.Error);
        var orderList = Assert.IsType<JsonArray>(result.Outputs["out"]!["body"]);
        Assert.Equal(2, orderList.Count);
        Assert.False(result.Outputs.ContainsKey("denied"));
        Assert.Equal(["start", "login", "orders", "out"], result.Steps.Select(s => s.NodeId));
    }

    [Fact]
    public async Task Flow_If_ForEach_Set_Output()
    {
        var (runner, _, c) = Setup();
        var f = new FlowDef { Name = "each" };
        f.Nodes.Add(N("start", FlowNodeKind.Start, "[1, 2]"));
        f.Nodes.Add(N("each", FlowNodeKind.ForEach, "value"));
        var order = N("order", FlowNodeKind.Request); order.Request = PathOf(c, "Order"); order.Inputs["id"] = "value";
        f.Nodes.Add(order);
        f.Nodes.Add(N("shipped?", FlowNodeKind.If, "value.body.shipped"));
        var keep = N("keep", FlowNodeKind.Set, "(vars.shipped || []).concat([value.body.id])"); keep.Variable = "shipped";
        f.Nodes.Add(keep);
        f.Nodes.Add(N("summary", FlowNodeKind.Evaluate, "({ shipped: vars.shipped, count: value.length })"));
        f.Nodes.Add(N("result", FlowNodeKind.Output));
        var wait = N("wait", FlowNodeKind.Delay); wait.DelayMs = 50;
        f.Nodes.Add(wait);
        f.Edges.AddRange([new("start", "out", "each"), new("each", "each", "order"), new("order", "success", "shipped?"), new("shipped?", "true", "keep"),
            new("shipped?", "false", "wait"), new("each", "done", "summary"), new("summary", "out", "result")]);
        var result = await runner.RunAsync(f, new FlowRunOptions(), null, CancellationToken.None);
        Assert.True(result.Passed, result.Error);
        Assert.Equal("{\"shipped\":[1],\"count\":2}", result.Outputs["result"]!.ToJsonString());
        Assert.Equal(2, result.Steps.Count(s => s.NodeId == "order"));
        Assert.Single(result.Steps, s => s.NodeId == "wait");
    }

    [Fact]
    public async Task Flow_Evaluate_Errors()
    {
        var (runner, _, _) = Setup();
        var f = new FlowDef { Name = "bad" };
        f.Nodes.AddRange([N("start", FlowNodeKind.Start, "1"), N("throws", FlowNodeKind.Evaluate, "value.nope.deeper"), N("loops", FlowNodeKind.Evaluate, "(function(){ while(true){} })()"),
            N("fine", FlowNodeKind.Evaluate, "value + 1"), N("after", FlowNodeKind.Output), N("ok", FlowNodeKind.Output)]);
        f.Edges.AddRange([new("start", "out", "throws"), new("throws", "out", "after"), new("start", "out", "loops"), new("start", "out", "fine"), new("fine", "out", "ok")]);
        var sw = Stopwatch.StartNew();
        var result = await runner.RunAsync(f, new FlowRunOptions(), null, CancellationToken.None);
        Assert.False(result.Passed);
        Assert.Contains("nope", result.Steps.Single(s => s.NodeId == "throws").Error);
        Assert.NotNull(result.Steps.Single(s => s.NodeId == "loops").Error);
        Assert.Equal("2", result.Outputs["ok"]!.ToJsonString());
        Assert.False(result.Outputs.ContainsKey("after"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"{sw.Elapsed}");
    }

    [Fact]
    public async Task Flow_MissingRequest()
    {
        var (runner, _, _) = Setup();
        var f = new FlowDef { Name = "gone" };
        var req = N("req", FlowNodeKind.Request); req.Request = "collections/shop/deleted.req.piml";
        f.Nodes.AddRange([N("start", FlowNodeKind.Start, "{}"), req, N("handled", FlowNodeKind.Output)]);
        f.Edges.AddRange([new("start", "out", "req"), new("req", "fail", "handled")]);
        var result = await runner.RunAsync(f, new FlowRunOptions(), null, CancellationToken.None);
        Assert.Contains("deleted.req.piml", result.Steps.Single(s => s.NodeId == "req").Error);
        Assert.True(result.Outputs.ContainsKey("handled"));
    }

    [Fact]
    public async Task Flow_Limits()
    {
        var (runner, _, _) = Setup();
        var cycle = new FlowDef { Name = "cycle" };
        cycle.Nodes.AddRange([N("start", FlowNodeKind.Start, "0"), N("inc", FlowNodeKind.Evaluate, "value + 1")]);
        cycle.Edges.AddRange([new("start", "out", "inc"), new("inc", "out", "inc")]);
        var sw = Stopwatch.StartNew();
        var r = await runner.RunAsync(cycle, new FlowRunOptions(MaxSteps: 300), null, CancellationToken.None);
        Assert.False(r.Passed);
        Assert.Contains("steps", r.Error);
        Assert.True(r.Steps.Count <= 301);

        var slow = new FlowDef { Name = "slow" };
        var wait = N("wait", FlowNodeKind.Delay); wait.DelayMs = 60_000;
        slow.Nodes.AddRange([N("start", FlowNodeKind.Start, "0"), wait]);
        slow.Edges.Add(new("start", "out", "wait"));
        sw.Restart();
        var timed = await runner.RunAsync(slow, new FlowRunOptions(Timeout: TimeSpan.FromMilliseconds(400)), null, CancellationToken.None);
        Assert.Contains("time", timed.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{sw.Elapsed}");
        using var cts = new CancellationTokenSource(300);
        sw.Restart();
        var stopped = await runner.RunAsync(slow, new FlowRunOptions(), null, cts.Token);
        Assert.True(stopped.Cancelled);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{sw.Elapsed}");
    }

    // Review fixes (1.0)

    [Fact]
    public async Task ReviewFix_LoopSideBranch_KeepsLastValue()
    {
        // inc feeds a check that loops back to it (wired first) and an Output (wired second): the Output must end with the last value.
        var (runner, _, _) = Setup();
        var f = new FlowDef { Name = "poll" };
        f.Nodes.AddRange([N("start", FlowNodeKind.Start, "0"), N("inc", FlowNodeKind.Evaluate, "value + 1"), N("again", FlowNodeKind.If, "value < 3"), N("last", FlowNodeKind.Output)]);
        f.Edges.AddRange([new("start", "out", "inc"), new("inc", "out", "again"), new("again", "true", "inc"), new("inc", "out", "last")]);
        var r = await runner.RunAsync(f, new FlowRunOptions(), null, CancellationToken.None);
        Assert.True(r.Passed, r.Error);
        Assert.Equal("3", r.Outputs["last"]!.ToJsonString());
    }

    [Fact]
    public async Task ReviewFix_MasksBeforeCutting()
    {
        var (runner, _, _) = Setup();
        const string secret = "TOPSECRET-abcdefghijklmnopqrstuvwxyz";
        var f = new FlowDef { Name = "long" };
        f.Nodes.AddRange([N("start", FlowNodeKind.Start, $"{{ \"pad\": \"{new string('x', 270)}\", \"secret\": \"{secret}\" }}"), N("out", FlowNodeKind.Output)]);
        f.Edges.Add(new("start", "out", "out"));
        var r = await runner.RunAsync(f, new FlowRunOptions(Mask: t => t.Replace(secret, "••••")), null, CancellationToken.None);
        Assert.All(r.Steps, s => Assert.DoesNotContain("TOPSEC", s.Detail));
    }

    [Fact]
    public async Task ReviewFix_CollectionVariables_StayInTheirCollection()
    {
        var (runner, store, c) = Setup();
        var setter = store.CreateRequest(c, "Set token", new RequestSpec { Url = "{{base}}/say/a" });
        setter.Spec.Scripts.Test = "pm.collectionVariables.set('token', 'tX');";
        store.Save(setter);
        var other = store.CreateCollection("Other");
        other.Variables.Add(new VariableDef("base", _url));
        other.Variables.Add(new VariableDef("token", "tY"));
        store.SaveFolder(other);
        var say = store.CreateRequest(other, "Say token", new RequestSpec { Url = "{{base}}/say/{{token}}" });
        var f = new FlowDef { Name = "two collections" };
        var a = N("a", FlowNodeKind.Request); a.Request = setter.RelativePath;
        var b = N("b", FlowNodeKind.Request); b.Request = say.RelativePath;
        f.Nodes.AddRange([N("start", FlowNodeKind.Start, "{}"), a, b, N("out", FlowNodeKind.Output)]);
        f.Edges.AddRange([new("start", "out", "a"), new("a", "success", "b"), new("b", "success", "out")]);
        var r = await runner.RunAsync(f, new FlowRunOptions(), null, CancellationToken.None);
        Assert.True(r.Passed, r.Error);
        Assert.Equal("tY", r.Outputs["out"]!["body"]!.GetValue<string>());
    }

    [Fact]
    public async Task ReviewFix_BrokenInput_GoesOutOfFail()
    {
        var (runner, _, c) = Setup();
        var f = new FlowDef { Name = "bad input" };
        var req = N("req", FlowNodeKind.Request); req.Request = PathOf(c, "Order"); req.Inputs["id"] = "value.nope.deeper";
        f.Nodes.AddRange([N("start", FlowNodeKind.Start, "{}"), req, N("handled", FlowNodeKind.Output)]);
        f.Edges.AddRange([new("start", "out", "req"), new("req", "fail", "handled")]);
        var r = await runner.RunAsync(f, new FlowRunOptions(), null, CancellationToken.None);
        Assert.Contains("Input id", r.Steps.Single(s => s.NodeId == "req").Error);
        Assert.True(r.Outputs.ContainsKey("handled"));
    }
}
