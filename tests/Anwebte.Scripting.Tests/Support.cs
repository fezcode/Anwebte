using Anwebte.Core.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Scripting.Tests;

public sealed class FakeProtector : ISecretProtector
{
    public byte[] Protect(byte[] data) => data.Reverse().ToArray();
    public byte[] Unprotect(byte[] data) => data.Reverse().ToArray();
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "anwebte-script-tests", Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

/// <summary>An in-process HTTP server: /echo returns the request as JSON, /set-cookie sets sid, /count counts hits.</summary>
public sealed class EchoServer : IAsyncDisposable
{
    readonly WebApplication _app;
    int _hits;
    public string Url { get; }
    public int Hits => _hits;

    EchoServer(WebApplication app) { _app = app; Url = app.Urls.First(); }

    public static async Task<EchoServer> StartAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        var app = b.Build();
        EchoServer? self = null;
        app.Map("/echo", async (HttpContext c) =>
        {
            Interlocked.Increment(ref self!._hits);
            var body = await new StreamReader(c.Request.Body).ReadToEndAsync();
            return Results.Json(new
            {
                method = c.Request.Method, path = c.Request.Path.Value, query = c.Request.QueryString.Value,
                headers = c.Request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.ToString()), body,
            });
        });
        app.Map("/set-cookie", (HttpContext c) => { c.Response.Headers.SetCookie = "sid=from-server; Path=/"; return "ok"; });
        await app.StartAsync();
        self = new EchoServer(app);
        return self;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
