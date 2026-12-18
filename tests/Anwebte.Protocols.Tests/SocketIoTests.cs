using System.Diagnostics;

namespace Anwebte.Protocols.Tests;

public sealed class SocketIoTests : IAsyncLifetime
{
    SioServer _server = null!;
    public async Task InitializeAsync() => _server = await SioServer.StartAsync();
    public async Task DisposeAsync() => await _server.DisposeAsync();

    static async Task Until(Func<bool> c, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!c()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(10); }
    }

    SocketIoOptions Options(string url, IReadOnlyList<string>? events = null) => new(new Uri(url), [], null, events ?? []);

    [Fact]
    public async Task SocketIo_ConnectNamespace()
    {
        await using var s = await SocketIoSession.ConnectAsync(Options(_server.Url), CancellationToken.None);
        await Until(() => s.Log.Snapshot().Any(m => m.Event == "welcome"));
        var welcome = s.Log.Snapshot().First(m => m.Event == "welcome");
        Assert.Equal(("in", "event", "[{\"hello\":\"world\"}]"), (welcome.Direction, welcome.Type, welcome.Data));
        Assert.Contains(s.Log.Snapshot(), m => m.Type == "open" && m.Data.Contains("namespace /"));

        await using var admin = await SocketIoSession.ConnectAsync(Options(_server.Url + "/admin"), CancellationToken.None);
        await Until(() => admin.Log.Snapshot().Any(m => m.Event == "welcome" && m.Data == "[\"admin\"]"));
    }

    [Fact]
    public async Task SocketIo_EmitWithAck()
    {
        await using var s = await SocketIoSession.ConnectAsync(Options(_server.Url), CancellationToken.None);
        await s.EmitAsync("echo", "{\"x\":1}");
        await Until(() => s.Log.Snapshot().Any(m => m.Direction == "in" && m.Event == "echo"));
        Assert.Equal("[{\"x\":1}]", s.Log.Snapshot().First(m => m.Direction == "in" && m.Event == "echo").Data);
        Assert.Contains(s.Log.Snapshot(), m => m.Direction == "out" && m.Event == "echo");
        var ack = await s.EmitWithAckAsync("sum", "[1, 2, 4]", TimeSpan.FromSeconds(3));
        Assert.Equal("[7]", ack);
        Assert.Contains(s.Log.Snapshot(), m => m.Type == "ack" && m.Data == "[7]");
    }

    [Fact]
    public async Task SocketIo_ListenEvents()
    {
        await using var s = await SocketIoSession.ConnectAsync(Options(_server.Url, ["welcome", "echo"]), CancellationToken.None);
        await s.EmitAsync("other", "1");
        await s.EmitAsync("echo", "\"done\"");
        await Until(() => s.Log.Snapshot().Any(m => m.Direction == "in" && m.Event == "echo"));
        Assert.DoesNotContain(s.Log.Snapshot(), m => m.Event == "noise");
    }

    [Fact]
    public async Task SocketIo_AnswersPings()
    {
        await using var s = await SocketIoSession.ConnectAsync(Options(_server.Url), CancellationToken.None);
        await Until(() => { lock (_server.Received) return _server.Received.Count(r => r == "3") >= 2; });
        Assert.True(s.IsOpen);
    }

    [Fact]
    public async Task SocketIo_PingTimeout_Closes()
    {
        await using var s = await SocketIoSession.ConnectAsync(Options(_server.Url + "?mode=noping"), CancellationToken.None);
        await Until(() => !s.IsOpen, 3000);
        Assert.Contains("ping", s.Log.Snapshot().Last().Data);
    }

    [Fact]
    public async Task SocketIo_MalformedPackets_AreSkipped()
    {
        await using var s = await SocketIoSession.ConnectAsync(Options(_server.Url), CancellationToken.None);
        await s.EmitAsync("bad", "1");
        await Until(() => s.Log.Snapshot().Any(m => m.Event == "after"));
        Assert.True(s.IsOpen);
        Assert.Contains(s.Log.Snapshot(), m => m.Type == "error" && m.Data.Contains("42{bad"));
    }
}
