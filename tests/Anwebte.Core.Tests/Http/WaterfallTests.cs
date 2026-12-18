using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Http;

public class WaterfallTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();

    public WaterfallTests(TestServer server) => _server = server;

    public void Dispose() => _dir.Dispose();

    async Task<ResponseResult> Send(RequestSpec spec)
    {
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp"));
        return await engine.SendAsync(RequestPreparer.Prepare(new RequestContext(spec, new AuthSpec { Type = "none" }, "", new VariableScopes(),
            SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path)), spec.Settings, default);
    }

    [Fact]
    public async Task Redirect_HopsRecorded()
    {
        var r = await Send(new RequestSpec { Url = _server.Url + "/login-redirect" });
        Assert.Equal(2, r.Hops.Count);
        Assert.Equal(302, r.Hops[0].Status);
        Assert.EndsWith("/login-redirect", r.Hops[0].Url);
        Assert.Contains(r.Hops[0].Headers, h => h.Key == "Location");
        Assert.Contains(r.Hops[0].Headers, h => h.Key == "Set-Cookie");
        Assert.Equal(200, r.Hops[1].Status);
        Assert.EndsWith("/echo", r.Hops[1].Url);
        Assert.Equal("GET", r.Hops[1].Method);
        Assert.True(r.Hops[0].Timings.Total > TimeSpan.Zero);
    }

    [Fact]
    public async Task SingleRequest_HasOneHop()
    {
        var r = await Send(new RequestSpec { Url = _server.Url + "/echo" });
        var hop = Assert.Single(r.Hops);
        Assert.Equal(200, hop.Status);
        Assert.Null(hop.Certificate);
    }

    [Fact]
    public async Task Tls_CertificateCaptured()
    {
        var spec = new RequestSpec { Url = _server.HttpsUrl + "/echo" };
        spec.Settings.VerifyTls = false;
        var r = await Send(spec);
        var cert = Assert.Single(r.Hops).Certificate;
        Assert.NotNull(cert);
        Assert.Equal("CN=localhost", cert!.Subject);
        Assert.Contains("localhost", cert.SubjectAltNames);
        Assert.Contains("127.0.0.1", cert.SubjectAltNames);
        Assert.True(cert.NotAfter > DateTimeOffset.UtcNow);
        Assert.NotEmpty(cert.Thumbprint);
        Assert.Contains("RemoteCertificateChainErrors", cert.PolicyErrors);
    }

    [Fact]
    public async Task Tls_FailedHandshake_StillReportsCertificate()
    {
        var r = await Send(new RequestSpec { Url = _server.HttpsUrl + "/echo" });
        Assert.Equal(ErrorKind.Tls, r.ErrorKind);
        Assert.Equal("CN=localhost", r.Hops.Single().Certificate!.Subject);
    }
}
