using System.Net;
using Anwebte.Core.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.App.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "anwebte-app-tests", Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string relative) => System.IO.Path.Combine(Path, relative);
    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public sealed class FakeProtector : ISecretProtector
{
    public byte[] Protect(byte[] plain) => plain.Select(b => (byte)(b ^ 0x5A)).ToArray();
    public byte[] Unprotect(byte[] cipher) => cipher.Select(b => (byte)(b ^ 0x5A)).ToArray();
}

/// <summary>A tiny local HTTP server for app tests.</summary>
public sealed class LocalServer : IAsyncDisposable
{
    public const string GraphQLSchema = """
        {"data":{"__schema":{"queryType":{"name":"Query"},"mutationType":null,"subscriptionType":null,"types":[
          {"kind":"OBJECT","name":"Query","description":null,"fields":[
            {"name":"user","description":"One user","args":[{"name":"id","description":null,"type":{"kind":"NON_NULL","name":null,"ofType":{"kind":"SCALAR","name":"ID","ofType":null}},"defaultValue":null}],"type":{"kind":"OBJECT","name":"User","ofType":null},"isDeprecated":false},
            {"name":"users","description":null,"args":[],"type":{"kind":"LIST","name":null,"ofType":{"kind":"OBJECT","name":"User","ofType":null}},"isDeprecated":false}],"inputFields":null,"enumValues":null},
          {"kind":"OBJECT","name":"User","description":null,"fields":[
            {"name":"id","description":null,"args":[],"type":{"kind":"SCALAR","name":"ID","ofType":null},"isDeprecated":false},
            {"name":"name","description":null,"args":[],"type":{"kind":"SCALAR","name":"String","ofType":null},"isDeprecated":false}],"inputFields":null,"enumValues":null},
          {"kind":"SCALAR","name":"ID","description":null,"fields":null,"inputFields":null,"enumValues":null},
          {"kind":"SCALAR","name":"String","description":null,"fields":null,"inputFields":null,"enumValues":null}]}}}
        """;

    readonly WebApplication _app;
    public string Url { get; }

    LocalServer(WebApplication app, string url)
    {
        _app = app;
        Url = url;
    }

    public static async Task<LocalServer> StartAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = b.Build();
        app.UseWebSockets();
        app.Map("/ws", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await ws.SendAsync(System.Text.Encoding.UTF8.GetBytes("{\"welcome\":\"" + ctx.Request.Headers["X-Test"] + "\"}"), System.Net.WebSockets.WebSocketMessageType.Text, true, default);
            var buf = new byte[65536];
            while (true)
            {
                var r = await ws.ReceiveAsync(buf, default);
                if (r.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) { await ws.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "", default); return; }
                var text = System.Text.Encoding.UTF8.GetString(buf, 0, r.Count);
                if (text.StartsWith("flood:"))
                {
                    // "flood:N" answers with N small messages as fast as possible.
                    for (var i = 0; i < int.Parse(text[6..]); i++)
                        await ws.SendAsync(System.Text.Encoding.UTF8.GetBytes("m" + i), System.Net.WebSockets.WebSocketMessageType.Text, true, default);
                    continue;
                }
                await ws.SendAsync(buf.AsMemory(0, r.Count), r.MessageType, true, default);
            }
        });
        app.Map("/echo", async (HttpContext ctx) =>
        {
            using var r = new StreamReader(ctx.Request.Body);
            var body = await r.ReadToEndAsync();
            return Results.Json(new { method = ctx.Request.Method, query = ctx.Request.QueryString.Value, body, header = ctx.Request.Headers["X-Test"].ToString() });
        });
        app.Map("/slow", async (CancellationToken ct) => { await Task.Delay(5000, ct); return "late"; });
        app.MapPost("/oauth/token", () => Results.Json(new { access_token = "cc-token", token_type = "Bearer", expires_in = 3600 }));
        app.Map("/xml", () => Results.Text("<a><b>1</b><b>2</b></a>", "application/xml"));
        app.MapPost("/graphql", () => Results.Text(GraphQLSchema, "application/json"));
        app.MapPost("/soap", (HttpContext c) => Results.Text(
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><s:Fault><faultcode>s:Client</faultcode><faultstring>action was "
            + c.Request.Headers["SOAPAction"] + "</faultstring></s:Fault></s:Body></s:Envelope>", "text/xml", statusCode: 500));
        app.Map("/binary", () => Results.Bytes(new byte[] { 0, 1, 2, 0xFF }, "application/octet-stream"));
        await app.StartAsync();
        return new LocalServer(app, app.Urls.First());
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
