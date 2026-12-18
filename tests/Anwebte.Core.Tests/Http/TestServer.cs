using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Anwebte.Core.Tests.Http;

/// <summary>An in-process Kestrel server with endpoints the engine tests need. Shared per test class.</summary>
public sealed class TestServer : IAsyncLifetime
{
    WebApplication? _app;
    public string Url { get; private set; } = "";
    public string HttpsUrl { get; private set; } = "";

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var cert = SelfSigned();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0);
            k.Listen(IPAddress.Loopback, 0, o => { o.UseHttps(cert); o.Protocols = HttpProtocols.Http1AndHttp2; });
        });
        var app = builder.Build();

        app.Map("/echo", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            var json = JsonSerializer.Serialize(new
            {
                method = ctx.Request.Method,
                path = ctx.Request.Path.Value,
                query = ctx.Request.QueryString.Value,
                headers = ctx.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                body,
                protocol = ctx.Request.Protocol,
            });
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(json);
        });
        app.Map("/users/{id}", (string id, HttpContext ctx) => Results.Json(new { id, query = ctx.Request.QueryString.Value }));
        app.Map("/status/{code:int}", (int code) => Results.StatusCode(code));
        app.Map("/big/{mb:int}", async (int mb, HttpContext ctx) =>
        {
            ctx.Response.ContentType = "text/plain";
            var chunk = Encoding.ASCII.GetBytes(new string('x', 1024 * 1024));
            for (var i = 0; i < mb; i++) await ctx.Response.Body.WriteAsync(chunk);
        });
        app.Map("/gzip", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.ContentEncoding = "gzip";
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            await using var gz = new GZipStream(ctx.Response.Body, CompressionLevel.Fastest, leaveOpen: true);
            await gz.WriteAsync(Encoding.UTF8.GetBytes("hello gzip ünicode"));
        });
        app.Map("/br", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.ContentEncoding = "br";
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            await using var br = new BrotliStream(ctx.Response.Body, CompressionLevel.Fastest, leaveOpen: true);
            await br.WriteAsync(Encoding.UTF8.GetBytes("hello brotli"));
        });
        app.Map("/latin1", async (HttpContext ctx) =>
        {
            ctx.Response.ContentType = "text/plain; charset=iso-8859-1";
            await ctx.Response.Body.WriteAsync(Encoding.Latin1.GetBytes("café"));
        });
        app.Map("/slow/{ms:int}", async (int ms, CancellationToken ct) => { await Task.Delay(ms, ct); return "done"; });
        app.Map("/set-cookie", (HttpContext ctx) => { ctx.Response.Headers.SetCookie = "sid=abc; Path=/"; return "ok"; });
        app.Map("/redirect", () => Results.Redirect("/echo"));
        app.Map("/login-redirect", (HttpContext ctx) => { ctx.Response.Headers.SetCookie = "session=xyz; Path=/"; return Results.Redirect("/echo"); });
        app.Map("/redirect-to", (string url) => Results.Redirect(url));
        app.Map("/redirect-code/{code:int}", (int code, HttpContext ctx) => { ctx.Response.StatusCode = code; ctx.Response.Headers.Location = "/echo"; return Task.CompletedTask; });
        app.Map("/loop", () => Results.Redirect("/loop"));
        app.Map("/needs-retry", (HttpContext ctx) => ctx.Request.Headers.ContainsKey("X-Retry") ? Results.Ok("ok") : Results.StatusCode(401));
        app.Map("/binary", async (HttpContext ctx) =>
        {
            ctx.Response.ContentType = "application/octet-stream";
            await ctx.Response.Body.WriteAsync(new byte[] { 0, 1, 2, 3, 0xFF, 0, 0x10, 0x20 });
        });

        await app.StartAsync();
        _app = app;
        var addresses = app.Urls.ToList();
        Url = addresses.First(a => a.StartsWith("http://", StringComparison.Ordinal));
        HttpsUrl = addresses.First(a => a.StartsWith("https://", StringComparison.Ordinal));
    }

    public async Task DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }

    static X509Certificate2 SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }
}
