using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Mock.Capture;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Mock.Tests;

public sealed class CaptureTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-capture-tests", Guid.NewGuid().ToString("N"));
    WebApplication _app = null!;
    string _http = "", _https = "";
    sealed class Plain : ISecretProtector { public byte[] Protect(byte[] p) => p.Select(b => (byte)(b ^ 0x5A)).ToArray(); public byte[] Unprotect(byte[] c) => Protect(c); }

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("localhost"); req.CertificateExtensions.Add(san.Build());
        using var self = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
        var cert = X509CertificateLoader.LoadPkcs12(self.Export(X509ContentType.Pfx), null);
        b.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0);
            k.Listen(IPAddress.Loopback, 0, o => o.UseHttps(cert));
        });
        _app = b.Build();
        _app.Map("/echo", async (HttpContext c) =>
        {
            using var r = new StreamReader(c.Request.Body);
            return Results.Json(new { method = c.Request.Method, query = c.Request.QueryString.Value, body = await r.ReadToEndAsync(), auth = c.Request.Headers.Authorization.ToString() });
        });
        await _app.StartAsync();
        _http = _app.Urls.First(u => u.StartsWith("http://"));
        _https = _app.Urls.First(u => u.StartsWith("https://")).Replace("127.0.0.1", "localhost");
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static int FreePort() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }

    // The proxy's own upstream connections accept the test server's self-signed certificate.
    static HttpMessageHandler Upstream() => new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false, SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true } };

    static HttpClient Through(CaptureProxy proxy, RemoteCertificateValidationCallback? tls = null) =>
        new(new SocketsHttpHandler { Proxy = new WebProxy(proxy.Url), UseProxy = true, SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = tls ?? ((_, _, _, _) => true) } });

    static async Task Until(Func<bool> c) { for (var i = 0; i < 200 && !c(); i++) await Task.Delay(20); }

    [Fact]
    public async Task Capture_Http_Recorded()
    {
        await using var proxy = new CaptureProxy(new CaptureOptions(FreePort()), Upstream());
        await proxy.StartAsync();
        Assert.StartsWith("http://127.0.0.1:", proxy.Url);
        using var http = Through(proxy);
        var r = await http.PostAsync(_http + "/echo?x=1", new StringContent("{\"a\":1}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("\"query\":\"?x=1\"", await r.Content.ReadAsStringAsync());
        await Until(() => proxy.Log.Snapshot().Count > 0);
        var e = Assert.Single(proxy.Log.Snapshot());
        Assert.Equal(("POST", _http + "/echo?x=1", 200, false), (e.Method, e.Url, e.Status, e.Tunnel));
        Assert.Equal("{\"a\":1}", e.RequestBody);
        Assert.Contains("\"method\":\"POST\"", e.ResponseBody);
        Assert.Contains(e.RequestHeaders, h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Capture_Https_TunnelOnly()
    {
        await using var proxy = new CaptureProxy(new CaptureOptions(FreePort()), Upstream());
        await proxy.StartAsync();
        using var http = Through(proxy);
        var body = await http.GetStringAsync(_https + "/echo?secret=1");
        Assert.Contains("GET", body);
        await Until(() => proxy.Log.Snapshot().Count > 0);
        var e = Assert.Single(proxy.Log.Snapshot());
        Assert.True(e.Tunnel);
        Assert.Equal("CONNECT", e.Method);
        Assert.DoesNotContain("echo", e.Url);
        Assert.Equal("", e.ResponseBody);
    }

    [Fact]
    public async Task Capture_Https_Decrypted()
    {
        using var root = CaptureRoot.LoadOrCreate(Path.Combine(_dir, "root"), new Plain());
        await using var proxy = new CaptureProxy(new CaptureOptions(FreePort(), root), Upstream());
        await proxy.StartAsync();
        X509Certificate2? seen = null;
        // The client trusts the capture root (as a machine where the user installed it would); nothing goes into a Windows store.
        using var http = Through(proxy, (_, cert, _, _) =>
        {
            if (cert is null) return false;
            seen = X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root.Certificate);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return chain.Build(seen);
        });
        var body = await http.GetStringAsync(_https + "/echo?q=2");
        Assert.Contains("\"query\":\"?q=2\"", body);
        Assert.Equal(root.Certificate.Subject, seen!.Issuer);
        await Until(() => proxy.Log.Snapshot().Count > 0);
        var e = Assert.Single(proxy.Log.Snapshot());
        Assert.False(e.Tunnel);
        Assert.Equal(_https + "/echo?q=2", e.Url);
        Assert.Contains("\"query\":\"?q=2\"", e.ResponseBody);
    }

    [Fact]
    public async Task Capture_Malformed_And_Huge()
    {
        await using var proxy = new CaptureProxy(new CaptureOptions(FreePort(), ReadTimeout: TimeSpan.FromMilliseconds(600)), Upstream());
        await proxy.StartAsync();
        var port = new Uri(proxy.Url).Port;
        async Task<string> Raw(byte[] send, bool stall = false)
        {
            using var c = new TcpClient();
            await c.ConnectAsync(IPAddress.Loopback, port);
            var s = c.GetStream();
            await s.WriteAsync(send);
            var buf = new byte[512];
            var sb = new StringBuilder();
            int n;
            try { while ((n = await s.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(5))) > 0) sb.Append(Encoding.ASCII.GetString(buf, 0, n)); }
            catch (IOException) { }
            return sb.ToString();
        }
        Assert.StartsWith("HTTP/1.1 400", await Raw(Encoding.ASCII.GetBytes("garbage\r\n\r\n")));
        Assert.StartsWith("HTTP/1.1 400", await Raw(Encoding.ASCII.GetBytes("GET /relative HTTP/1.1\r\nHost: x\r\n\r\n")));
        Assert.StartsWith("HTTP/1.1 431", await Raw(Encoding.ASCII.GetBytes("GET http://x/ HTTP/1.1\r\nX-Big: " + new string('a', 100_000) + "\r\n\r\n")));
        Assert.StartsWith("HTTP/1.1 413", await Raw(Encoding.ASCII.GetBytes($"POST {_http}/echo HTTP/1.1\r\nContent-Length: 999999999999\r\n\r\n")));
        // A body that never finishes: cut off after the read timeout, while another client is served meanwhile.
        var stalled = Raw(Encoding.ASCII.GetBytes($"POST {_http}/echo HTTP/1.1\r\nContent-Length: 100\r\n\r\nonly ten.."));
        using var http = Through(proxy);
        Assert.Contains("GET", await http.GetStringAsync(_http + "/echo"));
        Assert.True(await Task.WhenAny(stalled, Task.Delay(5000)) == stalled, "the stalled client was not cut off");
    }

    [Fact]
    public void Capture_SaveToCollection_SiftsSecrets()
    {
        var store = new WorkspaceStore(WorkspaceStore.Create(Path.Combine(_dir, "ws"), "W"), SecretVault.Load(Path.Combine(_dir, "v.bin"), new Plain()));
        var c = store.CreateCollection("Captured");
        var exchanges = new[]
        {
            new CapturedExchange(DateTimeOffset.Now, "GET", "https://api.example/users?page=2", [new("Authorization", "Bearer c4pt-t0k"), new("Accept", "application/json")], "",
                200, [new("Content-Type", "application/json")], "[1,2]", 12, false, null),
            new CapturedExchange(DateTimeOffset.Now, "CONNECT", "https://other.example:443", [], "", 200, [], "", 1, true, null),
        };
        var report = CaptureImport.Save(exchanges, c, store);
        Assert.Equal(1, report.Requests);
        var r = Assert.Single(c.Descendants().OfType<RequestItem>());
        Assert.Equal(("GET", "bearer"), (r.Spec.Method, r.Spec.Auth.Type));
        Assert.Equal("[1,2]", Assert.Single(store.Examples(r)).Body);
        var files = string.Concat(Directory.GetFiles(store.Workspace.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.DoesNotContain("c4pt-t0k", files);
    }

    [Fact]
    public void CaptureRoot_Persisted_And_Leaf()
    {
        var dir = Path.Combine(_dir, "root2");
        string thumb;
        using (var root = CaptureRoot.LoadOrCreate(dir, new Plain()))
        {
            thumb = root.Certificate.Thumbprint;
            Assert.True(root.Certificate.HasPrivateKey);
            var leaf = root.LeafFor("api.example");
            Assert.Same(leaf, root.LeafFor("API.example"));
            Assert.Equal(root.Certificate.Subject, leaf.Issuer);
            Assert.Contains("api.example", leaf.GetNameInfo(X509NameType.DnsName, false));
        }
        using (var again = CaptureRoot.LoadOrCreate(dir, new Plain())) Assert.Equal(thumb, again.Certificate.Thumbprint);
        // Not a plain PFX on disk: it goes through the protector.
        var file = Directory.GetFiles(dir).Single();
        Assert.ThrowsAny<CryptographicException>(() => X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(file), null));
    }
}
