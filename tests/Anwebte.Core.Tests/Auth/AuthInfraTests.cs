using System.Net;
using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Tests.Http;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Auth;

public class AuthInfraTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();

    public AuthInfraTests(TestServer server) => _server = server;

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("client_secret")] [InlineData("access_token")] [InlineData("refresh_token")] [InlineData("consumer_secret")]
    [InlineData("token_secret")] [InlineData("secret_key")] [InlineData("session_token")] [InlineData("auth_key")]
    [InlineData("private_key")] [InlineData("passphrase")] [InlineData("client_token")] [InlineData("secret")]
    public void NewSensitiveFields_GoToVault(string field)
    {
        var spec = new RequestSpec { Name = "n" };
        spec.Auth.Type = "oauth2";
        spec.Auth.Fields[field] = "literal-secret-value";
        Assert.DoesNotContain("literal-secret-value", RequestFileCodec.Write(spec, "r").Text);
    }

    [Fact]
    public void Types_InDisplayOrder()
    {
        var order = AuthResolver.DisplayOrder;
        var types = AuthResolver.Types.ToList();
        Assert.Equal(["inherit", "none"], types.Take(2));
        var positions = types.Skip(2).Select(t => order.ToList().IndexOf(t) is var i and >= 0 ? i : int.MaxValue).ToList();
        Assert.Equal(positions.Order(), positions);
        Assert.Contains("basic", types);
    }

    [Fact]
    public void Fields_DescribeEveryApplier()
    {
        foreach (var applier in AuthResolver.Appliers)
        {
            Assert.False(string.IsNullOrWhiteSpace(applier.Label));
            Assert.NotEmpty(applier.Fields);
            Assert.Equal(applier.Fields.Count, applier.Fields.Select(f => f.Name).Distinct().Count());
            foreach (var f in applier.Fields.Where(f => f.Kind == AuthFieldKind.Secret))
                Assert.Contains(f.Name, AuthSpec.SensitiveFields);
        }
    }

    sealed class CountingHandshake : IAuthApplier, IAuthHandshake
    {
        public int Calls;
        public string Type => "test-handshake";
        public string Label => "Test";
        public IReadOnlyList<AuthField> Fields { get; } = [new("token", "Token", AuthFieldKind.Text)];
        public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> fields) { }

        public Task<HttpRequestMessage?> OnResponseAsync(HttpRequestMessage sent, HttpResponseMessage response, IReadOnlyDictionary<string, string> fields, CancellationToken ct)
        {
            Calls++;
            var retry = new HttpRequestMessage(sent.Method, sent.RequestUri);
            retry.Headers.TryAddWithoutValidation("X-Retry", "1");
            return Task.FromResult<HttpRequestMessage?>(retry);
        }
    }

    async Task<(ResponseResult r, CountingHandshake h)> SendWithHandshake(string path)
    {
        var h = new CountingHandshake();
        AuthResolver.Register(h);
        var auth = new AuthSpec { Type = h.Type };
        var spec = new RequestSpec { Url = _server.Url + path };
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp"));
        var prepared = RequestPreparer.Prepare(new RequestContext(spec, auth, "x", new VariableScopes(),
            SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path));
        return (await engine.SendAsync(prepared, spec.Settings, default), h);
    }

    [Fact]
    public async Task Handshake_RetriesOnceOn401()
    {
        var (r, h) = await SendWithHandshake("/needs-retry");
        Assert.Equal(1, h.Calls);
        Assert.Equal(200, r.Status);
    }

    [Fact]
    public async Task Handshake_NotCalledOn200()
    {
        var (r, h) = await SendWithHandshake("/echo");
        Assert.Equal(0, h.Calls);
        Assert.Equal(200, r.Status);
    }
}
