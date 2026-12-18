using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Network;
using Anwebte.Core.State;
using Anwebte.Core.Tests.Http;
using Anwebte.Core.Tests.Network;
using Anwebte.Core.Variables;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Logging;

namespace Anwebte.Core.Tests;

public class ReviewFix02Tests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();
    readonly SecretVault _vault;

    public ReviewFix02Tests(TestServer server)
    {
        _server = server;
        _vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
    }

    public void Dispose() => _dir.Dispose();

    async Task<ResponseResult> Send(RequestSpec spec, AuthSpec auth, HttpEngine? engine = null)
    {
        var own = engine is null;
        engine ??= new HttpEngine(new CookieJar(), _dir.File("tmp"));
        try
        {
            return await engine.SendAsync(RequestPreparer.Prepare(new RequestContext(spec, auth, "collections/c", new VariableScopes(), _vault, _dir.Path)), spec.Settings, default);
        }
        finally { if (own) engine.Dispose(); }
    }

    // Critical 1
    [Fact]
    public async Task Digest_NotAnsweredAfterCrossOriginRedirect()
    {
        var target = _server.Url.Replace("127.0.0.1", "localhost") + "/digest/md5";
        var auth = new AuthSpec { Type = "digest" };
        auth.Fields["username"] = TestServer.DigestUser;
        auth.Fields["password"] = TestServer.DigestPassword;
        var r = await Send(new RequestSpec { Url = _server.Url + "/redirect-to?url=" + Uri.EscapeDataString(target) }, auth);
        Assert.Equal(401, r.Status);
        var same = await Send(new RequestSpec { Url = _server.Url + "/redirect-to?url=" + Uri.EscapeDataString(_server.Url + "/digest/md5") }, auth);
        Assert.Equal(200, same.Status);
    }

    // Important 3
    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    public async Task OAuth2_AuthUrl_MustBeHttp(string url)
    {
        var f = new Dictionary<string, string> { ["auth_url"] = url, ["client_id"] = "c", ["access_token_url"] = _server.Url + "/oauth/token" };
        var opened = false;
        await Assert.ThrowsAsync<AuthException>(() => OAuth2Flows.AuthorizationCodeAsync(f, _ => { opened = true; return Task.CompletedTask; }, TimeSpan.FromSeconds(2), default));
        Assert.False(opened);
    }

    // Important 4
    [Fact]
    public async Task OAuth2_TokenRequest_DoesNotFollowRedirects()
    {
        var f = new Dictionary<string, string>
        {
            ["access_token_url"] = _server.Url + "/oauth/token-redirect", ["client_id"] = "client", ["client_secret"] = "secret",
            ["client_authentication"] = "body",
        };
        var e = await Assert.ThrowsAsync<AuthException>(() => OAuth2Flows.ClientCredentialsAsync(f, default));
        Assert.Contains("redirect", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OAuth2_TokenRequest_UsesEngineNetwork()
    {
        using var proxy = new TestProxy();
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp2")) { Network = NetworkProfile.Empty with { Proxy = new ProxySettings(ProxyMode.Custom, proxy.Url) } };
        var auth = new AuthSpec { Type = "oauth2" };
        auth.Fields["grant"] = "client_credentials";
        auth.Fields["access_token_url"] = _server.Url + "/oauth/token";
        auth.Fields["client_id"] = "client";
        auth.Fields["client_secret"] = "secret";
        var r = await Send(new RequestSpec { Url = _server.Url + "/oauth/me" }, auth, engine);
        Assert.Equal("Bearer cc-token", r.Body!.ReadText());
        Assert.Contains(proxy.Log, l => l.StartsWith("POST " + _server.Url + "/oauth/token"));
    }

    // Important 5
    [Fact]
    public async Task OAuth2_ConcurrentRefresh_IsSingleFlight()
    {
        var store = new OAuth2TokenStore(_vault);
        store.Save("collections/c", "rot", new OAuth2Token("old", "rot-1", DateTimeOffset.UtcNow.AddMinutes(-1), "Bearer", ""));
        var before = TestServer.RotatingRefreshCalls;
        var auth = new AuthSpec { Type = "oauth2" };
        auth.Fields["grant"] = "authorization_code";
        auth.Fields["access_token_url"] = _server.Url + "/oauth/rotating";
        auth.Fields["client_id"] = "client";
        auth.Fields["client_secret"] = "secret";
        auth.Fields["token_name"] = "rot";
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp3"));
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send(new RequestSpec { Url = _server.Url + "/oauth/me" }, auth, engine)));
        Assert.All(results, r => Assert.Equal("Bearer rot-access", r.Body!.ReadText()));
        Assert.Equal(1, TestServer.RotatingRefreshCalls - before);
    }

    [Fact]
    public async Task Vault_ConcurrentWrites_DoNotThrow()
    {
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(() =>
        {
            _vault.Set($"k{i}", "v");
            _vault.Save();
        })));
        Assert.Equal(50, SecretVault.Load(_dir.File("v.bin"), new FakeProtector()).Keys.Count(k => k.StartsWith('k')));
    }

    // Important 6
    [Fact]
    public async Task AuthQueryValues_AreRedactedInResolvedUrl()
    {
        var oauth2 = new AuthSpec { Type = "oauth2" };
        oauth2.Fields["access_token"] = "tok-123";
        oauth2.Fields["add_to"] = "query";
        var r = await Send(new RequestSpec { Url = _server.Url + "/echo?x=1" }, oauth2);
        Assert.DoesNotContain("tok-123", r.ResolvedUrl);
        Assert.Contains("x=1", r.ResolvedUrl);

        var oauth1 = new AuthSpec { Type = "oauth1" };
        oauth1.Fields["signature_method"] = "PLAINTEXT";
        oauth1.Fields["consumer_key"] = "ck";
        oauth1.Fields["consumer_secret"] = "cs-secret";
        oauth1.Fields["token_secret"] = "ts-secret";
        oauth1.Fields["add_to"] = "query";
        var r1 = await Send(new RequestSpec { Url = _server.Url + "/echo" }, oauth1);
        Assert.DoesNotContain("cs-secret", Uri.UnescapeDataString(r1.ResolvedUrl));
    }

    // Important 7
    [Fact]
    public async Task GarbledCaBundle_NamesTheFile()
    {
        var bad = _dir.File("garbled.pem");
        File.WriteAllText(bad, "not a certificate");
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp4")) { Network = NetworkProfile.Empty with { CaBundlePath = bad } };
        var r = await Send(new RequestSpec { Url = _server.HttpsUrl + "/echo" }, new AuthSpec { Type = "none" }, engine);
        Assert.Equal(ErrorKind.Other, r.ErrorKind);
        Assert.Contains("garbled.pem", r.ErrorMessage);
    }

    [Fact]
    public async Task GarbledPfx_NamesTheFile()
    {
        var bad = _dir.File("broken.pfx");
        File.WriteAllText(bad, "nope");
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp5"))
        {
            Network = NetworkProfile.Empty with { ClientCertificates = [new ClientCertificate("127.0.0.1", bad, null, null, null)] },
        };
        var spec = new RequestSpec { Url = _server.HttpsUrl + "/echo" };
        spec.Settings.VerifyTls = false;
        var r = await Send(spec, new AuthSpec { Type = "none" }, engine);
        Assert.Contains("broken.pfx", r.ErrorMessage);
    }

    // Important 8
    [Fact]
    public async Task CustomCa_RootOnly_UsesServerIntermediate()
    {
        using var rootKey = RSA.Create(2048);
        var rootReq = new CertificateRequest("CN=Test Root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        rootReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, false));
        using var root = rootReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(60));

        using var interKey = RSA.Create(2048);
        var interReq = new CertificateRequest("CN=Test Intermediate", interKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        interReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        interReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        interReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(interReq.PublicKey, false));
        interReq.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));
        using var interPub = interReq.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(50), RandomNumberGenerator.GetBytes(8));
        using var inter = interPub.CopyWithPrivateKey(interKey);
        // On Windows, .NET imports a server's intermediates into the user's CA store; this test's one is removed afterwards
        // (left behind, a fresh one per run piles up until Windows can no longer build chains).
        using var cleanup = new IntermediateCleanup(inter.Thumbprint);

        using var leafKey = RSA.Create(2048);
        var leafReq = new CertificateRequest("CN=localhost", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        san.AddDnsName("localhost");
        leafReq.CertificateExtensions.Add(san.Build());
        leafReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        leafReq.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(inter, true, false));
        using var leafPub = leafReq.Create(inter, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(10), RandomNumberGenerator.GetBytes(8));
        var leaf = X509CertificateLoader.LoadPkcs12(leafPub.CopyWithPrivateKey(leafKey).Export(X509ContentType.Pfx), null);

        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, o => o.UseHttps(new HttpsConnectionAdapterOptions
        {
            ServerCertificate = leaf,
            ServerCertificateChain = [X509CertificateLoader.LoadCertificate(inter.RawData)],
        })));
        await using var app = b.Build();
        app.MapGet("/ok", () => "ok");
        await app.StartAsync();

        var bundle = _dir.File("root.pem");
        File.WriteAllText(bundle, root.ExportCertificatePem());
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp6")) { Network = NetworkProfile.Empty with { CaBundlePath = bundle } };
        var r = await Send(new RequestSpec { Url = app.Urls.First() + "/ok" }, new AuthSpec { Type = "none" }, engine);
        Assert.Equal(200, r.Status);
    }

    // Important 9
    [Fact]
    public async Task ProxyUrlUserInfo_IsUsedAsCredentials()
    {
        using var proxy = new TestProxy { RequiredAuth = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("pu:p@ss")) };
        var url = proxy.Url.Replace("http://", "http://pu:p%40ss@");
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp7")) { Network = NetworkProfile.Empty with { Proxy = new ProxySettings(ProxyMode.Custom, url) } };
        var r = await Send(new RequestSpec { Url = _server.Url + "/echo" }, new AuthSpec { Type = "none" }, engine);
        Assert.Equal(200, r.Status);
    }

    // Important 10
    [Fact]
    public async Task OAuth2_RedirectUri_SentAsTyped()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
        var redirect = $"http://localhost:{port}/cb";
        var f = new Dictionary<string, string>
        {
            ["auth_url"] = _server.Url + "/oauth/authorize", ["access_token_url"] = _server.Url + "/oauth/token",
            ["client_id"] = "client-typed-redirect", ["client_secret"] = "secret", ["redirect_uri"] = redirect, ["pkce"] = "off",
        };
        using var browser = new HttpClient();
        var token = await OAuth2Flows.AuthorizationCodeAsync(f, async u => { await browser.GetAsync(u); }, TimeSpan.FromSeconds(10), default);
        Assert.Equal(redirect, TestServer.RedirectUris["client-typed-redirect"]);
        Assert.Equal("ac-token", token.AccessToken);
    }

    [Fact]
    public async Task OAuth2_NonLoopbackRedirectUri_IsRejected()
    {
        var f = new Dictionary<string, string>
        {
            ["auth_url"] = _server.Url + "/oauth/authorize", ["client_id"] = "c", ["redirect_uri"] = "https://app.example.com/callback",
        };
        await Assert.ThrowsAsync<AuthException>(() => OAuth2Flows.AuthorizationCodeAsync(f, _ => Task.CompletedTask, TimeSpan.FromSeconds(2), default));
    }

    // Important 11
    [Theory]
    [InlineData("/a b/c", "execute-api", "/a%2520b/c")]
    [InlineData("/a b/c", "s3", "/a%20b/c")]
    [InlineData("/documents and settings/", "service", "/documents%2520and%2520settings/")]
    public void SigV4_CanonicalPath_DoubleEncodesExceptS3(string path, string service, string expected) =>
        Assert.Equal(expected, AwsSigV4Auth.CanonicalPath(new Uri("https://h.example.com" + path).AbsolutePath, service));

    sealed class IntermediateCleanup(string thumbprint) : IDisposable
    {
        public void Dispose()
        {
            if (!OperatingSystem.IsWindows()) return;
            using var store = new X509Store(StoreName.CertificateAuthority, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            foreach (var c in store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false)) store.Remove(c);
        }
    }
}
