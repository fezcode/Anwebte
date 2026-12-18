using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Scripting;

namespace Anwebte.Protocols.Tests;

public sealed class WebSocketTests : IAsyncLifetime
{
    WsServer _server = null!;
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "anwebte-ws", Guid.NewGuid().ToString("N"));

    public async Task InitializeAsync() => _server = await WsServer.StartAsync();
    public async Task DisposeAsync() { await _server.DisposeAsync(); try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    static async Task Until(Func<bool> condition, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("condition not met"); await Task.Delay(10); }
    }

    WebSocketConnectOptions Options(string path, IReadOnlyList<KeyValuePair<string, string>>? headers = null, IReadOnlyList<string>? protocols = null, int max = 10_000) =>
        new(new Uri(_server.Url + path), headers ?? [], protocols ?? [], null, max);

    [Fact]
    public async Task WebSocket_ConnectSendReceive()
    {
        await using var s = await WebSocketSession.ConnectAsync(Options("/ws/echo"), CancellationToken.None);
        Assert.True(s.IsOpen);
        await Until(() => s.Log.Count >= 2);
        Assert.Equal(("system", "open"), (s.Log.Snapshot()[0].Direction, s.Log.Snapshot()[0].Type));
        Assert.Equal("world", (string?)JsonNode.Parse(s.Log.Snapshot()[1].Data)!["hello"]);
        await s.SendTextAsync("ping");
        await Until(() => s.Log.Snapshot().Any(m => m.Direction == "in" && m.Data == "ping"));
        Assert.Contains(s.Log.Snapshot(), m => m.Direction == "out" && m.Data == "ping");
        await s.CloseAsync();
        await Until(() => !s.IsOpen);
        Assert.Contains(s.Log.Snapshot(), m => m.Type == "close" && m.Data.Contains("1000"));
    }

    [Fact]
    public async Task WebSocket_HeadersAndSubprotocol()
    {
        await using var s = await WebSocketSession.ConnectAsync(Options("/ws/echo", [new("X-Test", "abc"), new("Authorization", "Bearer t")], ["chat.v2", "chat.v1"]), CancellationToken.None);
        Assert.Equal("chat.v2", s.Subprotocol);
        await Until(() => s.Log.Count >= 2);
        var hello = JsonNode.Parse(s.Log.Snapshot()[1].Data)!;
        Assert.Equal(("abc", "Bearer t", "chat.v2"), ((string?)hello["header"], (string?)hello["auth"], (string?)hello["protocol"]));
    }

    [Fact]
    public async Task WebSocket_Binary()
    {
        await using var s = await WebSocketSession.ConnectAsync(Options("/ws/echo"), CancellationToken.None);
        await s.SendBinaryAsync([1, 2, 250]);
        await Until(() => s.Log.Snapshot().Any(m => m.Direction == "in" && m.Type == "binary"));
        var m = s.Log.Snapshot().Last(x => x.Direction == "in" && x.Type == "binary");
        Assert.Equal("AQL6", m.Data);
        Assert.Equal(3, m.Size);
    }

    [Theory]
    [InlineData("/ws/close", "4000", "bye")]
    [InlineData("/ws/drop", "lost", "")]
    public async Task WebSocket_ServerDrops_ReportsClose(string path, string expected1, string expected2)
    {
        await using var s = await WebSocketSession.ConnectAsync(Options(path), CancellationToken.None);
        await Until(() => !s.IsOpen);
        var close = s.Log.Snapshot().Last();
        Assert.Equal("close", close.Type);
        Assert.Contains(expected1, close.Data);
        Assert.Contains(expected2, close.Data);
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task WebSocket_Flood_IsCapped()
    {
        var before = GC.GetTotalMemory(true);
        await using var s = await WebSocketSession.ConnectAsync(Options("/ws/flood", max: 1000), CancellationToken.None);
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1000, s.Log.Count);
        Assert.True(s.Log.Dropped > 90_000, $"dropped {s.Log.Dropped}");
        Assert.Equal("close", s.Log.Snapshot().Last().Type);
        Assert.True(GC.GetTotalMemory(true) - before < 50_000_000);
    }

    [Fact]
    public async Task WebSocket_ConnectFailure_IsAProtocolException()
    {
        var e = await Assert.ThrowsAsync<ProtocolException>(() => WebSocketSession.ConnectAsync(new WebSocketConnectOptions(new Uri("ws://127.0.0.1:1/x"), [], [], null), CancellationToken.None));
        Assert.Contains("127.0.0.1:1", e.Message);
    }

    [Fact]
    public async Task WebSocket_UsesEngine_SendsJarCookies()
    {
        var jar = new CookieJar();
        var http = _server.Url.Replace("ws://", "http://");
        jar.Store(new Uri(http + "/"), ["sid=from-jar; Path=/"]);
        var engine = new HttpEngine(jar, _tmp);
        var options = SocketConnect.For(engine, new Uri(_server.Url + "/ws/echo"), [], [], new RequestSettings());
        await using var s = await WebSocketSession.ConnectAsync(options, CancellationToken.None);
        await Until(() => s.Log.Count >= 2);
        Assert.Contains("sid=from-jar", (string?)JsonNode.Parse(s.Log.Snapshot()[1].Data)!["cookie"]);
    }

    [Fact]
    public async Task WebSocket_OnMessageScript_Tests()
    {
        await using var s = await WebSocketSession.ConnectAsync(Options("/ws/echo"), CancellationToken.None);
        await Until(() => s.Log.Count >= 2);
        var hello = s.Log.Snapshot()[1];
        var ctx = new ScriptContext
        {
            EventName = "message",
            Message = new SocketMessage(hello.Data, hello.Type, hello.Direction, null),
            SocketSend = data => s.SendTextAsync(data),
        };
        var o = await new JintScriptEngine().RunAsync(new ScriptRun("on message", """
            pm.test('greeting', () => pm.expect(pm.message.json().hello).to.equal('world'));
            pm.test('direction', () => pm.expect(pm.message.direction).to.equal('in'));
            await pm.socket.send('pong from script');
            """), ctx, CancellationToken.None);
        Assert.True(o.Ok, o.Error);
        Assert.All(ctx.Tests, t => Assert.True(t.Passed, t.Error));
        await Until(() => { lock (_server.Received) return _server.Received.Contains("pong from script"); });
    }
}
