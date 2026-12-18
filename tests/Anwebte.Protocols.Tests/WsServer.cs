using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Protocols.Tests;

/// <summary>WebSocket endpoints: /ws/echo (hello first, then echo), /ws/close (closes 4000 "bye"), /ws/drop (vanishes), /ws/flood.</summary>
public sealed class WsServer : IAsyncDisposable
{
    readonly WebApplication _app;
    public string Url { get; }
    public List<string> Received { get; } = new();

    WsServer(WebApplication app) { _app = app; Url = app.Urls.First().Replace("http://", "ws://"); }

    public static async Task<WsServer> StartAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        var app = b.Build();
        app.UseWebSockets();
        WsServer? self = null;
        app.Map("/ws/{mode}", async (string mode, HttpContext c) =>
        {
            if (!c.WebSockets.IsWebSocketRequest) { c.Response.StatusCode = 400; return; }
            var proto = c.WebSockets.WebSocketRequestedProtocols.FirstOrDefault();
            using var ws = await c.WebSockets.AcceptWebSocketAsync(proto);
            async Task Send(string text) => await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default);
            switch (mode)
            {
                case "echo":
                    await Send(JsonSerializer.Serialize(new { hello = "world", header = c.Request.Headers["X-Test"].ToString(), cookie = c.Request.Headers.Cookie.ToString(), auth = c.Request.Headers.Authorization.ToString(), protocol = proto ?? "" }));
                    var buf = new byte[1 << 16];
                    while (true)
                    {
                        var r = await ws.ReceiveAsync(buf, default);
                        if (r.MessageType == WebSocketMessageType.Close) { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "ok", default); return; }
                        var data = buf[..r.Count];
                        if (r.MessageType == WebSocketMessageType.Text) lock (self!.Received) self.Received.Add(Encoding.UTF8.GetString(data));
                        await ws.SendAsync(data, r.MessageType, r.EndOfMessage, default);
                    }
                case "close":
                    await Send("closing");
                    await ws.CloseAsync((WebSocketCloseStatus)4000, "bye", default);
                    return;
                case "drop":
                    await Send("about to vanish");
                    await Task.Delay(100);
                    c.Abort();
                    return;
                case "flood":
                    for (var i = 0; i < 100_000; i++) await Send("m" + i);
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", default);
                    return;
            }
        });
        await app.StartAsync();
        self = new WsServer(app);
        return self;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
