using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Network;
using Anwebte.Core.State;
using Anwebte.Core.Variables;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Logging;

namespace Anwebte.Core.Tests.Network;

public sealed class MtlsServer : IAsyncLifetime
{
    WebApplication? _app;
    public string Url { get; private set; } = "";
    public X509Certificate2 ServerCert { get; } = Certs.SelfSigned("CN=localhost", server: true);

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, o => o.UseHttps(new HttpsConnectionAdapterOptions
        {
            ServerCertificate = ServerCert,
            ClientCertificateMode = ClientCertificateMode.AllowCertificate,
            ClientCertificateValidation = (_, _, _) => true,
        })));
        var app = b.Build();
        app.Map("/whoami-cert", (HttpContext ctx) => ctx.Connection.ClientCertificate?.Subject ?? "none");
        await app.StartAsync();
        _app = app;
        Url = app.Urls.First();
    }

    public async Task DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }
}

static class Certs
{
    public static X509Certificate2 SelfSigned(string subject, bool server)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (server)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            req.CertificateExtensions.Add(san.Build());
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        }
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2")], false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }
}

public class CertificateTests : IClassFixture<MtlsServer>, IDisposable
{
    readonly MtlsServer _server;
    readonly TempDir _dir = new();

    public CertificateTests(MtlsServer server) => _server = server;

    public void Dispose() => _dir.Dispose();

    async Task<ResponseResult> Send(NetworkProfile profile, bool verify)
    {
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp")) { Network = profile };
        var spec = new RequestSpec { Url = _server.Url + "/whoami-cert" };
        spec.Settings.VerifyTls = verify;
        return await engine.SendAsync(RequestPreparer.Prepare(new RequestContext(spec, new AuthSpec { Type = "none" }, "", new VariableScopes(),
            SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path)), spec.Settings, default);
    }

    [Fact]
    public async Task ClientCert_PresentedToMatchingHost()
    {
        var client = Certs.SelfSigned("CN=anwebte-client", server: false);
        var pfx = _dir.File("client.pfx");
        File.WriteAllBytes(pfx, client.Export(X509ContentType.Pfx, "pw"));
        var profile = NetworkProfile.Empty with { ClientCertificates = [new ClientCertificate("127.0.0.1", pfx, null, null, "pw")] };
        var r = await Send(profile, verify: false);
        Assert.Equal("CN=anwebte-client", r.Body!.ReadText());

        var other = NetworkProfile.Empty with { ClientCertificates = [new ClientCertificate("*.example.com", pfx, null, null, "pw")] };
        Assert.Equal("none", (await Send(other, verify: false)).Body!.ReadText());
    }

    [Fact]
    public async Task ClientCert_PemPair_Works()
    {
        var client = Certs.SelfSigned("CN=pem-client", server: false);
        File.WriteAllText(_dir.File("c.crt"), client.ExportCertificatePem());
        File.WriteAllText(_dir.File("c.key"), client.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());
        var profile = NetworkProfile.Empty with { ClientCertificates = [new ClientCertificate("127.0.0.1", null, _dir.File("c.crt"), _dir.File("c.key"), null)] };
        Assert.Equal("CN=pem-client", (await Send(profile, verify: false)).Body!.ReadText());
    }

    [Fact]
    public async Task ClientCert_MissingFile_IsError()
    {
        var profile = NetworkProfile.Empty with { ClientCertificates = [new ClientCertificate("127.0.0.1", _dir.File("missing.pfx"), null, null, null)] };
        var r = await Send(profile, verify: false);
        Assert.Equal(ErrorKind.Other, r.ErrorKind);
        Assert.Contains("missing.pfx", r.ErrorMessage);
    }

    [Fact]
    public async Task CustomCa_TrustsSelfSignedServer()
    {
        Assert.Equal(ErrorKind.Tls, (await Send(NetworkProfile.Empty, verify: true)).ErrorKind);
        var bundle = _dir.File("ca.pem");
        File.WriteAllText(bundle, _server.ServerCert.ExportCertificatePem());
        var r = await Send(NetworkProfile.Empty with { CaBundlePath = bundle }, verify: true);
        Assert.Equal(200, r.Status);
    }

    [Theory]
    [InlineData("api.example.com", "*.example.com", true)]
    [InlineData("example.com", "*.example.com", false)]
    [InlineData("api.example.com:8443", "api.example.com:8443", true)]
    [InlineData("api.example.com:443", "api.example.com:8443", false)]
    [InlineData("api.example.com:443", "api.example.com", true)]
    public void HostPattern_Matching(string target, string pattern, bool expected)
    {
        var parts = target.Split(':');
        var port = parts.Length > 1 ? int.Parse(parts[1]) : 443;
        Assert.Equal(expected, ClientCertificate.Matches(pattern, parts[0], port));
    }
}
