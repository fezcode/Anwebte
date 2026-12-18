using System.Diagnostics;
using System.Text.Json.Nodes;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Network;
using Anwebte.Core.State;
using Anwebte.Protocols.Grpc;

namespace Anwebte.Protocols.Tests;

public sealed class GrpcTests : IAsyncLifetime
{
    GrpcServer _server = null!;
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "anwebte-grpc-tests", Guid.NewGuid().ToString("N"));
    static readonly string Protos = Path.Combine(AppContext.BaseDirectory, "Protos");

    public async Task InitializeAsync() => _server = await GrpcServer.StartAsync();
    public async Task DisposeAsync() { await _server.DisposeAsync(); try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    GrpcTarget Target(string? url = null, NetworkProfile? network = null, params (string, string)[] metadata)
    {
        var engine = new HttpEngine(new CookieJar(), _tmp);
        if (network is not null) engine.Network = network;
        return GrpcTarget.For(engine, new Uri(url ?? _server.Url), metadata.Select(m => new KeyValuePair<string, string>(m.Item1, m.Item2)).ToList(), new RequestSettings());
    }

    static async Task Until(Func<bool> c, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!c()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(10); }
    }

    static List<string> In(IStreamSession s) => s.Log.Snapshot().Where(m => m.Direction == "in").Select(m => JsonNode.Parse(m.Data)!.ToJsonString()).ToList();

    [Fact]
    public async Task Grpc_Unary_ByReflection()
    {
        var target = Target();
        var set = await GrpcReflection.LoadAsync(target, CancellationToken.None);
        Assert.Contains(set.Services, s => s.FullName == "shop.Catalog");
        var r = await GrpcCall.UnaryAsync(target, set.Method("shop.Catalog", "GetItem")!, """{ "id": 7 }""", null, CancellationToken.None);
        Assert.Equal((0, "OK"), (r.StatusCode, r.StatusName));
        Assert.Equal("item 7", JsonNode.Parse(r.Body!)!["name"]!.GetValue<string>());
        Assert.True(r.Size > 0);
    }

    [Fact]
    public async Task Grpc_Unary_ByProtoFiles()
    {
        var set = ProtoSet.Load([Path.Combine(Protos, "shop", "catalog.proto")], [Protos]);
        var r = await GrpcCall.UnaryAsync(Target(), set.Method("shop.Catalog", "Echo")!, """{ "text": "héllo", "i64": "-5", "at": "2026-12-18T10:00:00Z", "counts": { "a": 1 } }""", null, CancellationToken.None);
        Assert.Equal(0, r.StatusCode);
        var body = JsonNode.Parse(r.Body!)!;
        Assert.Equal(("héllo", "-5", "2026-12-18T10:00:00Z", 1), (body["text"]!.GetValue<string>(), body["i64"]!.GetValue<string>(), body["at"]!.GetValue<string>(), body["counts"]!["a"]!.GetValue<int>()));
        // A message that does not fit the type never leaves the machine.
        var calls = GrpcServer.FailCalls;
        await Assert.ThrowsAsync<ProtoException>(() => GrpcCall.UnaryAsync(Target(), set.Method("shop.Catalog", "Fail")!, """{ "code": "five" }""", null, CancellationToken.None));
        Assert.Equal(calls, GrpcServer.FailCalls);
    }

    [Fact]
    public async Task Grpc_ServerStreaming()
    {
        var target = Target();
        var set = await GrpcReflection.LoadAsync(target, CancellationToken.None);
        await using var s = await GrpcCall.StartAsync(target, set.Method("shop.Catalog", "ListItems")!, ["""{ "count": 3, "delayMs": 20 }"""], null, CancellationToken.None);
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, In(s).Count);
        Assert.Contains("\"name\":\"item 3\"", In(s)[2]);
        Assert.Contains(s.Log.Snapshot(), m => m.Direction == "out" && m.Data.Contains("count"));
        Assert.Contains(s.Log.Snapshot(), m => m.Type == "close" && m.Data.Contains("OK"));
        Assert.False(s.IsOpen);
    }

    [Fact]
    public async Task Grpc_ClientStreaming()
    {
        var target = Target();
        var set = await GrpcReflection.LoadAsync(target, CancellationToken.None);
        await using var s = await GrpcCall.StartAsync(target, set.Method("shop.Catalog", "AddItems")!, ["""{ "name": "a" }""", """{ "name": "b" }"""], null, CancellationToken.None);
        await s.SendAsync("""{ "name": "c" }""");
        await s.CloseAsync();
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        var summary = JsonNode.Parse(Assert.Single(In(s)))!;
        Assert.Equal(3, summary["count"]!.GetValue<int>());
        Assert.Equal("[\"a\",\"b\",\"c\"]", summary["names"]!.ToJsonString());
    }

    [Fact]
    public async Task Grpc_Bidi()
    {
        var target = Target();
        var set = await GrpcReflection.LoadAsync(target, CancellationToken.None);
        await using var s = await GrpcCall.StartAsync(target, set.Method("shop.Catalog", "Chat")!, [], null, CancellationToken.None);
        await s.SendAsync("""{ "text": "hi" }""");
        await Until(() => In(s).Count == 1);
        await s.SendAsync("""{ "text": "again" }""");
        await Until(() => In(s).Count == 2);
        Assert.Contains("echo: again", In(s)[1]);
        // A bad message is reported in the timeline and the call goes on.
        await Assert.ThrowsAsync<ProtoException>(() => s.SendAsync("""{ "nope": 1 }"""));
        Assert.True(s.IsOpen);
        await s.CloseAsync();
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(s.Log.Snapshot(), m => m.Type == "close" && m.Data.Contains("OK"));
    }

    [Fact]
    public async Task Grpc_Metadata_HeadersAndTrailers()
    {
        var target = Target(null, null, ("x-user", "ada"));
        var set = await GrpcReflection.LoadAsync(target, CancellationToken.None);
        var r = await GrpcCall.UnaryAsync(target, set.Method("shop.Catalog", "GetItem")!, """{ "id": 1 }""", null, CancellationToken.None);
        Assert.Equal("item 1 for ada", JsonNode.Parse(r.Body!)!["name"]!.GetValue<string>());
        Assert.Contains(r.Headers, h => h.Key == "x-served-by" && h.Value == "test");
        Assert.Contains(r.Trailers, h => h.Key == "x-trailer" && h.Value == "t1");
    }

    [Fact]
    public async Task Grpc_ErrorStatus_AndDeadline()
    {
        var target = Target();
        var set = await GrpcReflection.LoadAsync(target, CancellationToken.None);
        var fail = set.Method("shop.Catalog", "Fail")!;
        var r = await GrpcCall.UnaryAsync(target, fail, """{ "code": 5, "message": "no such thing" }""", null, CancellationToken.None);
        Assert.Equal((5, "NOT_FOUND", "no such thing"), (r.StatusCode, r.StatusName, r.StatusDetail));
        Assert.Null(r.Body);
        Assert.Contains(r.Trailers, t => t.Key == "why" && t.Value == "testing");

        var sw = Stopwatch.StartNew();
        var late = await GrpcCall.UnaryAsync(target, fail, """{ "code": 0, "sleepMs": 5000 }""", TimeSpan.FromMilliseconds(300), CancellationToken.None);
        Assert.Equal((4, "DEADLINE_EXCEEDED"), (late.StatusCode, late.StatusName));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");

        // Nothing listening: UNAVAILABLE with the reason, not an exception.
        var down = await GrpcCall.UnaryAsync(Target("http://127.0.0.1:1"), fail, "{}", TimeSpan.FromSeconds(3), CancellationToken.None);
        Assert.Equal(14, down.StatusCode);
        Assert.Contains("127.0.0.1:1", down.StatusDetail);
    }

    [Fact]
    public async Task Grpc_Tls_WithCustomCa()
    {
        var trusted = Target(_server.TlsUrl, new NetworkProfile([], _server.CaPemPath, ProxySettings.Off));
        var set = await GrpcReflection.LoadAsync(trusted, CancellationToken.None);
        var r = await GrpcCall.UnaryAsync(trusted, set.Method("shop.Catalog", "GetItem")!, """{ "id": 2 }""", null, CancellationToken.None);
        Assert.Equal(0, r.StatusCode);

        var untrusted = await GrpcCall.UnaryAsync(Target(_server.TlsUrl), set.Method("shop.Catalog", "GetItem")!, """{ "id": 2 }""", TimeSpan.FromSeconds(5), CancellationToken.None);
        // grpc-dotnet reports a rejected certificate as INTERNAL; the detail carries the reason.
        Assert.False(untrusted.Ok);
        Assert.Contains("certificate", untrusted.StatusDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Grpc_Unary_Cancel_IsCancellation()
    {
        var target = Target();
        var set = await GrpcReflection.LoadAsync(target, CancellationToken.None);
        using var cts = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GrpcCall.UnaryAsync(target, set.Method("shop.Catalog", "Fail")!, """{ "sleepMs": 5000 }""", null, cts.Token));
    }
}
