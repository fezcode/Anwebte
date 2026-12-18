using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Protocols.Tests;

public sealed class SseTests : IAsyncLifetime
{
    WebApplication _app = null!;
    string _url = "";

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.Map("/events", async (HttpContext c) =>
        {
            c.Response.ContentType = "text/event-stream";
            async Task W(string s) { await c.Response.WriteAsync(s); await c.Response.Body.FlushAsync(); }
            if (c.Request.Headers["Last-Event-ID"].ToString() is { Length: > 0 } last) await W($"event: resumed\ndata: {last}\n\n");
            await W(": comment\n\n");
            await W("id: 1\nevent: tick\ndata: one\n\n");
            await Task.Delay(50);
            await W("id: 2\ndata: line a\ndata: line b\n\n");
            await Task.Delay(50);
            await W("data: {\"n\":3}\r\n\r\n");
            if (c.Request.Query["keep"] == "1") await Task.Delay(Timeout.Infinite, c.RequestAborted);
        });
        await _app.StartAsync();
        _url = _app.Urls.First();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    static async Task Until(Func<bool> c, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!c()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(10); }
    }

    [Fact]
    public void Sse_ParseEvents()
    {
        var p = new SseParser();
        var events = p.Feed("\uFEFFdata: YHOO\ndata: +2\ndata: 10\n\n: test stream\n\ndata: first event\nid: 1\n\ndata:second event\nid\n\ndata:  third event\n\nevent: add\r\ndata: 73857293\r\n\revent: x\nretry: 5000\n").ToList();
        Assert.Equal([("message", "YHOO\n+2\n10"), ("message", "first event"), ("message", "second event"), ("message", " third event"), ("add", "73857293")],
            events.Select(e => (e.Event, e.Data)));
        Assert.Equal("1", events[1].Id);
        Assert.Equal("", events[2].Id);
        Assert.Equal(5000, p.Retry);
        // Split anywhere: the same events come out.
        var q = new SseParser();
        var split = "id: 9\nevent: tick\ndata: a\n\n".Select(ch => q.Feed(ch.ToString()).ToList()).SelectMany(x => x).ToList();
        Assert.Equal(("tick", "a", "9"), (split.Single().Event, split.Single().Data, split.Single().Id));
    }

    [Fact]
    public async Task Sse_ReceiveStream()
    {
        await using var s = await SseSession.ConnectAsync(new SseOptions(new Uri(_url + "/events?keep=1"), [], null, null), CancellationToken.None);
        await Until(() => s.Log.Snapshot().Count(m => m.Direction == "in") == 3);
        var ins = s.Log.Snapshot().Where(m => m.Direction == "in").ToList();
        Assert.Equal([("tick", "one"), ("message", "line a\nline b"), ("message", "{\"n\":3}")], ins.Select(m => (m.Event, m.Data)));
        Assert.Equal("2", s.LastEventId);
        Assert.True(s.IsOpen);
        await Assert.ThrowsAsync<ProtocolException>(() => ((IStreamSession)s).SendAsync("x"));
        await s.CloseAsync();
        Assert.False(s.IsOpen);
    }

    [Fact]
    public async Task Sse_ServerDrops()
    {
        await using var s = await SseSession.ConnectAsync(new SseOptions(new Uri(_url + "/events"), [], null, null), CancellationToken.None);
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(s.IsOpen);
        Assert.Equal("close", s.Log.Snapshot().Last().Type);
        Assert.Contains("ended", s.Log.Snapshot().Last().Data);
    }

    [Fact]
    public async Task Sse_LastEventId_OnReconnect()
    {
        await using var s = await SseSession.ConnectAsync(new SseOptions(new Uri(_url + "/events?keep=1"), [], null, "41"), CancellationToken.None);
        await Until(() => s.Log.Snapshot().Any(m => m.Event == "resumed"));
        Assert.Equal("41", s.Log.Snapshot().First(m => m.Event == "resumed").Data);
    }

    [Fact]
    public async Task Sse_NotAnEventStream_IsAnError()
    {
        var e = await Assert.ThrowsAsync<ProtocolException>(() => SseSession.ConnectAsync(new SseOptions(new Uri(_url + "/nope"), [], null, null), CancellationToken.None));
        Assert.Contains("404", e.Message);
    }

    [Fact]
    public void Sse_EndlessLine_IsCapped()
    {
        var p = new SseParser(maxChars: 1000);
        var chunk = new string('x', 10_000);
        Assert.Empty(p.Feed("data: "));
        for (var i = 0; i < 100; i++) Assert.Empty(p.Feed(chunk));
        Assert.True(p.BufferedChars <= 1000 + 16, $"{p.BufferedChars} chars buffered");
        for (var i = 0; i < 50; i++) p.Feed("data: " + chunk[..500] + "\n");
        Assert.True(p.BufferedChars <= 1000 + 16, $"{p.BufferedChars} chars buffered");
        var e = Assert.Single(p.Feed("\n"));
        Assert.True(e.Truncated);
        Assert.True(e.Data.Length <= 1000);
        var next = Assert.Single(p.Feed("data: ok\n\n"));
        Assert.Equal(("ok", false), (next.Data, next.Truncated));
    }
}
