using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Protocols.Tests;

/// <summary>A tiny Engine.IO v4 / Socket.IO v5 server over WebSocket: "?mode=noping" never pings.</summary>
public sealed class SioServer : IAsyncDisposable
{
    readonly WebApplication _app;
    public string Url { get; }
    public List<string> Received { get; } = new();

    SioServer(WebApplication app) { _app = app; Url = app.Urls.First(); }

    public static async Task<SioServer> StartAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        var app = b.Build();
        app.UseWebSockets();
        SioServer? self = null;
        app.Map("/socket.io/", async (HttpContext c) =>
        {
            if (c.Request.Query["EIO"] != "4" || c.Request.Query["transport"] != "websocket" || !c.WebSockets.IsWebSocketRequest) { c.Response.StatusCode = 400; return; }
            var noPing = c.Request.Query["mode"] == "noping";
            using var ws = await c.WebSockets.AcceptWebSocketAsync();
            var gate = new SemaphoreSlim(1, 1);
            async Task Send(string text)
            {
                await gate.WaitAsync();
                try { await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default); } finally { gate.Release(); }
            }
            await Send("0{\"sid\":\"s1\",\"upgrades\":[],\"pingInterval\":300,\"pingTimeout\":200,\"maxPayload\":1000000}");
            using var cts = new CancellationTokenSource();
            if (!noPing) _ = Task.Run(async () => { while (!cts.IsCancellationRequested) { await Task.Delay(300); try { await Send("2"); } catch { return; } } });
            var buf = new byte[65536];
            try
            {
                while (true)
                {
                    var r = await ws.ReceiveAsync(buf, default);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    var text = Encoding.UTF8.GetString(buf, 0, r.Count);
                    lock (self!.Received) self.Received.Add(text);
                    if (text == "40") { await Send("40{\"sid\":\"n1\"}"); await Send("42[\"welcome\",{\"hello\":\"world\"}]"); }
                    else if (text == "40/admin,") { await Send("40/admin,{\"sid\":\"n2\"}"); await Send("42/admin,[\"welcome\",\"admin\"]"); }
                    else if (text.StartsWith("42[\"echo\"")) await Send(text);
                    else if (text.StartsWith("421[\"sum\",")) { var nums = text["421[\"sum\",".Length..^1].Split(',').Sum(int.Parse); await Send($"431[{nums}]"); }
                    else if (text.StartsWith("42[\"other\"")) await Send("42[\"noise\",1]");
                    else if (text.StartsWith("42[\"bad\"")) { await Send("42{bad"); await Send("42[1]"); await Send("4299999999999999[\"x\"]"); await Send("42[\"after\",1]"); }
                }
            }
            catch (WebSocketException) { }
            cts.Cancel();
        });
        await app.StartAsync();
        self = new SioServer(app);
        return self;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
