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
        app.Map("/digest/{algo}", (string algo, HttpContext ctx) => DigestCheck(ctx, algo == "sha256" ? "SHA-256" : "MD5"));
        app.Map("/digest-reject", (HttpContext ctx) =>
        {
            ctx.Response.Headers.WWWAuthenticate = "Digest realm=\"test\", qop=\"auth\", nonce=\"n123\", opaque=\"o1\"";
            return Results.StatusCode(401);
        });
        app.MapPost("/oauth/token", async (HttpContext ctx) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var basic = ctx.Request.Headers.Authorization.ToString();
            var basicClient = basic.StartsWith("Basic ") ? Encoding.UTF8.GetString(Convert.FromBase64String(basic[6..])) : "";
            var clientId = basicClient.Length > 0 ? Uri.UnescapeDataString(basicClient.Split(':')[0]) : form["client_id"].ToString();
            var clientOk = (basicClient.StartsWith("client") && basicClient.EndsWith(":secret"))
                           || (form["client_id"].ToString().StartsWith("client") && form["client_secret"] == "secret");
            if (!clientOk) return Results.Json(new { error = "invalid_client" }, statusCode: 401);
            return form["grant_type"].ToString() switch
            {
                "client_credentials" => Results.Json(new { access_token = "cc-token", token_type = "Bearer", expires_in = 3600, scope = form["scope"].ToString() }),
                "password" when form["username"] == "ada" && form["password"] == "pw" => Results.Json(new { access_token = "pw-token", token_type = "Bearer", refresh_token = "r1", expires_in = 1 }),
                "refresh_token" when form["refresh_token"] == "r1" => Results.Json(new { access_token = "refreshed-token", token_type = "Bearer", expires_in = 3600, refresh_token = "r2" }),
                "authorization_code" when form["code"] == "the-code" && OAuthChallengeOk(clientId, form["code_verifier"].ToString()) =>
                    Results.Json(new { access_token = "ac-token", token_type = "Bearer", expires_in = 3600, refresh_token = "ac-refresh" }),
                _ => Results.Json(new { error = "invalid_grant" }, statusCode: 400),
            };
        });
        app.MapGet("/oauth/authorize", (HttpContext ctx) =>
        {
            var client = ctx.Request.Query["client_id"].ToString();
            Challenges[client] = ctx.Request.Query["code_challenge"].ToString();
            RedirectUris[client] = ctx.Request.Query["redirect_uri"].ToString();
            var redirect = ctx.Request.Query["redirect_uri"].ToString();
            var state = ctx.Request.Query["state"].ToString();
            return ctx.Request.Query["response_type"] == "token"
                ? Results.Redirect($"{redirect}#access_token=implicit-token&token_type=Bearer&expires_in=3600&state={state}")
                : Results.Redirect($"{redirect}?code=the-code&state={state}");
        });
        app.MapPost("/oauth/token-redirect", () => Results.Redirect("/oauth/token", permanent: false, preserveMethod: true));
        app.MapPost("/oauth/rotating", async (HttpContext ctx) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            Interlocked.Increment(ref RotatingRefreshCalls);
            if (form["refresh_token"] != "rot-1") return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
            await Task.Delay(200);
            return Results.Json(new { access_token = "rot-access", token_type = "Bearer", expires_in = 3600, refresh_token = "rot-2" });
        });
        app.MapGet("/oauth/me", (HttpContext ctx) => Results.Text(ctx.Request.Headers.Authorization.ToString()));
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

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Challenges = new();
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> RedirectUris = new();
    public static int RotatingRefreshCalls;

    static bool OAuthChallengeOk(string clientId, string verifier)
    {
        var challenge = Challenges.GetValueOrDefault(clientId, "");
        if (challenge.Length == 0) return true;
        var computed = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return computed == challenge;
    }

    public const string DigestUser = "ada", DigestPassword = "s3cret", DigestRealm = "test@anwebte", DigestNonce = "dcd98b7102dd2f0e8b11d0f600bfb0c093";

    static IResult DigestCheck(HttpContext ctx, string algorithm)
    {
        IResult Challenge()
        {
            ctx.Response.Headers.WWWAuthenticate = $"Digest realm=\"{DigestRealm}\", qop=\"auth\", algorithm={algorithm}, nonce=\"{DigestNonce}\", opaque=\"5ccc069c403ebaf9f0171e9517f40e41\"";
            return Results.StatusCode(401);
        }
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Digest ", StringComparison.Ordinal)) return Challenge();
        var p = System.Text.RegularExpressions.Regex.Matches(header, "(\\w+)=(?:\"([^\"]*)\"|([^,\\s]*))")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
        string H(string s) => Convert.ToHexString(algorithm == "SHA-256" ? SHA256.HashData(Encoding.UTF8.GetBytes(s)) : MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
        var ha1 = H($"{DigestUser}:{DigestRealm}:{DigestPassword}");
        var ha2 = H($"{ctx.Request.Method}:{p.GetValueOrDefault("uri")}");
        var expected = H($"{ha1}:{DigestNonce}:{p.GetValueOrDefault("nc")}:{p.GetValueOrDefault("cnonce")}:auth:{ha2}");
        return p.GetValueOrDefault("username") == DigestUser && p.GetValueOrDefault("response") == expected ? Results.Ok("digest ok") : Challenge();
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
