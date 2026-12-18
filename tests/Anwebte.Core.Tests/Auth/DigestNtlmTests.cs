using System.Net;
using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Tests.Http;
using Anwebte.Core.Variables;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Anwebte.Core.Tests.Auth;

public class DigestNtlmTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();
    readonly HttpEngine _engine;

    public DigestNtlmTests(TestServer server)
    {
        _server = server;
        _engine = new HttpEngine(new CookieJar(), _dir.File("tmp"));
    }

    public void Dispose()
    {
        _engine.Dispose();
        _dir.Dispose();
    }

    Task<ResponseResult> Send(string url, AuthSpec auth, string method = "GET")
    {
        var spec = new RequestSpec { Url = url, Method = method };
        return _engine.SendAsync(RequestPreparer.Prepare(new RequestContext(spec, auth, "x", new VariableScopes(),
            SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path)), spec.Settings, default);
    }

    static AuthSpec Digest(string user = TestServer.DigestUser, string password = TestServer.DigestPassword)
    {
        var a = new AuthSpec { Type = "digest" };
        a.Fields["username"] = user;
        a.Fields["password"] = password;
        return a;
    }

    [Theory]
    [InlineData("md5")]
    [InlineData("sha256")]
    public async Task Digest_Md5_And_Sha256_Pass(string algo)
    {
        var r = await Send(_server.Url + "/digest/" + algo, Digest());
        Assert.Equal(200, r.Status);
        Assert.Contains("digest ok", r.Body!.ReadText());
    }

    [Fact]
    public async Task Digest_WrongPassword_Returns401()
    {
        Assert.Equal(401, (await Send(_server.Url + "/digest/md5", Digest(password: "nope"))).Status);
    }

    [Fact]
    public async Task Digest_NoChallenge_PassesThrough()
    {
        var r = await Send(_server.Url + "/echo", Digest());
        Assert.Equal(200, r.Status);
    }

    [Fact]
    public async Task Digest_RejectedTwice_Returns401()
    {
        var r = await Send(_server.Url + "/digest-reject", Digest());
        Assert.Equal(401, r.Status);
        Assert.Equal(ErrorKind.None, r.ErrorKind);
    }

    [Fact]
    public void Digest_ComputesRfc7616Example()
    {
        // RFC 7616 section 3.9.1, MD5 example.
        var header = DigestAuth.BuildHeader("Mufasa", "Circle of Life", "GET", "/dir/index.html",
            "http-auth@example.org", "7ypf/xlj9XXwfDPEoM4URrv/xwf94BcCAzFZH4GiTo0v", "auth", "MD5", "f2/wE4q74E6zIJEtWaHKaf5wv/H5QzzpXusqGemxURZJ",
            1, "FQhe/qaU925kfnzjCev0ciny7QMkPqMAFRtzCUYo5tdS");
        Assert.Contains("response=\"8ca523f5e9506fed4657c9700eebdbec\"", header);
    }

    [Fact]
    public async Task Ntlm_AgainstNegotiateServer_WithWindowsLogin()
    {
        if (!OperatingSystem.IsWindows()) return;
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        b.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
        b.Services.AddAuthorization();
        await using var app = b.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/whoami", (HttpContext ctx) => ctx.User.Identity?.Name ?? "").RequireAuthorization();
        await app.StartAsync();
        var auth = new AuthSpec { Type = "ntlm" };
        var r = await Send(app.Urls.First() + "/whoami", auth);
        Assert.Equal(200, r.Status);
        Assert.Contains(Environment.UserName, r.Body!.ReadText(), StringComparison.OrdinalIgnoreCase);
    }
}
