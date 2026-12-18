using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Tests.Http;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Auth;

public class OAuthTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    readonly HttpEngine _engine;

    public OAuthTests(TestServer server)
    {
        _server = server;
        _vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        _engine = new HttpEngine(new CookieJar(), _dir.File("tmp"));
    }

    public void Dispose()
    {
        _engine.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void OAuth1_SignatureMatchesKnownExample()
    {
        // The widely used Twitter documentation example (HMAC-SHA1, POST with a form body).
        var sig = OAuth1Auth.Signature("POST", new Uri("https://api.twitter.com/1.1/statuses/update.json?include_entities=true"),
            [new("status", "Hello Ladies + Gentlemen, a signed OAuth request!")],
            new Dictionary<string, string>
            {
                ["oauth_consumer_key"] = "xvz1evFS4wEEPTGEFPHBog",
                ["oauth_nonce"] = "kYjzVBB8Y0ZFabxSWbWovY3uYSQ2pTgmZeNu2VS4cg",
                ["oauth_signature_method"] = "HMAC-SHA1",
                ["oauth_timestamp"] = "1318622958",
                ["oauth_token"] = "370773112-GmHxMAgYyLbNEtIKZeRNFsMKPR9EyMZeS9weJAEb",
                ["oauth_version"] = "1.0",
            },
            "HMAC-SHA1", "kAcSOqF21Fu85e7zjz7ZN2U4ZRhfV3WpwPAoE3Z7kBw", "LswwdoUaIvS8ltyTt5jkRh4J50vUPVVHtR2YPi5kE", null);
        Assert.Equal("hCtSmYh+iHYCEqBWrE7C7hYmtUk=", sig);
    }

    AuthSpec OAuth2(string grant)
    {
        var a = new AuthSpec { Type = "oauth2" };
        a.Fields["grant"] = grant;
        a.Fields["access_token_url"] = _server.Url + "/oauth/token";
        a.Fields["auth_url"] = _server.Url + "/oauth/authorize";
        a.Fields["client_id"] = "client";
        a.Fields["client_secret"] = "secret";
        a.Fields["token_name"] = "main";
        return a;
    }

    Task<ResponseResult> Send(AuthSpec auth)
    {
        var spec = new RequestSpec { Url = _server.Url + "/oauth/me" };
        return _engine.SendAsync(RequestPreparer.Prepare(new RequestContext(spec, auth, "collections/c", new VariableScopes(), _vault, _dir.Path)), spec.Settings, default);
    }

    [Fact]
    public async Task OAuth2_ClientCredentials_SavesTokenAndApplies()
    {
        var r = await Send(OAuth2("client_credentials"));
        Assert.Equal("Bearer cc-token", r.Body!.ReadText());
        var token = new OAuth2TokenStore(_vault).Get("collections/c", "main");
        Assert.Equal("cc-token", token!.AccessToken);
    }

    [Fact]
    public async Task OAuth2_ExpiredToken_RefreshesBeforeSend()
    {
        var store = new OAuth2TokenStore(_vault);
        store.Save("collections/c", "main", new OAuth2Token("old", "r1", DateTimeOffset.UtcNow.AddMinutes(-1), "Bearer", ""));
        var r = await Send(OAuth2("password"));
        Assert.Equal("Bearer refreshed-token", r.Body!.ReadText());
        Assert.Equal("r2", store.Get("collections/c", "main")!.RefreshToken);
    }

    [Fact]
    public async Task OAuth2_AuthCode_Pkce_LoopbackExchange()
    {
        var auth = OAuth2("authorization_code");
        auth.Fields["pkce"] = "S256";
        var fields = auth.Fields.ToDictionary(k => k.Key, k => k.Value);
        using var browser = new HttpClient();
        var token = await OAuth2Flows.AuthorizationCodeAsync(fields, async uri => { await browser.GetAsync(uri); }, TimeSpan.FromSeconds(10), default);
        Assert.Equal("ac-token", token.AccessToken);
        Assert.Equal("ac-refresh", token.RefreshToken);
    }

    [Fact]
    public async Task OAuth2_Implicit_ReadsTokenFromFragment()
    {
        var auth = OAuth2("implicit");
        var fields = auth.Fields.ToDictionary(k => k.Key, k => k.Value);
        // A real browser runs the page's script; the test does what it does: follow the fragment to /token.
        var token = await OAuth2Flows.ImplicitAsync(fields, async uri =>
        {
            using var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            var first = await h.GetAsync(uri);
            var location = first.Headers.Location!;
            var fragment = location.Fragment.TrimStart('#');
            var loopback = location.GetLeftPart(UriPartial.Path);
            await h.GetAsync(loopback);
            await h.GetAsync(new Uri(new Uri(loopback), "/token?" + fragment));
        }, TimeSpan.FromSeconds(10), default);
        Assert.Equal("implicit-token", token.AccessToken);
    }

    [Fact]
    public async Task OAuth2_TokensOnlyInVault()
    {
        var auth = OAuth2("client_credentials");
        await Send(auth);
        var spec = new RequestSpec { Name = "r" };
        spec.Auth = auth;
        var text = RequestFileCodec.Write(spec, "r").Text;
        Assert.DoesNotContain("cc-token", text);
        Assert.DoesNotContain("secret", text.Replace("client_secret", "").Replace("(vault)", ""));
        var history = new HistoryStore(_dir.File("h"));
        history.Add(new HistoryEntry(DateTimeOffset.Now, "GET", "u", 200, 1, 1, null, spec, null));
        var raw = string.Concat(Directory.GetFiles(_dir.File("h")).Select(File.ReadAllText));
        Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("cc-token")), raw);
    }

    [Fact]
    public async Task OAuth2_PastedAccessToken_IsUsedDirectly()
    {
        var a = new AuthSpec { Type = "oauth2" };
        a.Fields["access_token"] = "pasted";
        Assert.Equal("Bearer pasted", (await Send(a)).Body!.ReadText());
    }
}
