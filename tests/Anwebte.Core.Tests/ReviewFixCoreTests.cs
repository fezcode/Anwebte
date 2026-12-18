using System.Text.Json;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Paste;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Tests.Http;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests;

public class ReviewFixCoreTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    // Critical 1
    [Fact]
    public void Curl_BrowserCopy_MovesCredentialsOutOfHeaders()
    {
        var text = "curl 'https://api.test/me' -H 'authorization: Bearer abc.def' -H 'cookie: sid=1; theme=dark' -H 'X-Api-Key: k123' -b 'extra=2' -H 'accept: */*'";
        var r = CurlParser.ParseWithReport(text)!;
        var spec = r.Spec;
        Assert.Equal("bearer", spec.Auth.Type);
        Assert.Equal("abc.def", spec.Auth.Fields["token"]);
        Assert.DoesNotContain(spec.Headers, h => h.Key.Equals("authorization", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(spec.Headers, h => h.Key.Equals("cookie", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(spec.Headers, h => h.Key.Equals("x-api-key", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["X-Api-Key"], r.DroppedHeaders);
        Assert.Equal(["sid=1", "theme=dark", "extra=2"], r.Cookies);
        Assert.Equal(1, r.MovedCredentials);
        var text2 = RequestFileCodec.Write(spec, "me").Text;
        Assert.DoesNotContain("abc.def", text2);
        Assert.DoesNotContain("k123", text2);
    }

    [Fact]
    public void Curl_ApiKeyHeaderAlone_BecomesApiKeyAuth()
    {
        var r = CurlParser.ParseWithReport("curl https://x.test -H 'X-Api-Key: k1'")!;
        Assert.Equal("apikey", r.Spec.Auth.Type);
        Assert.Equal("X-Api-Key", r.Spec.Auth.Fields["key"]);
        Assert.Equal("k1", r.Spec.Auth.Fields["value"]);
        Assert.Empty(r.Spec.Headers);
    }

    [Fact]
    public void Curl_BasicAuthorizationHeader_BecomesBasicAuth()
    {
        var r = CurlParser.ParseWithReport("curl https://x.test -H 'Authorization: Basic YWRhOnMzY3JldA=='")!;
        Assert.Equal("basic", r.Spec.Auth.Type);
        Assert.Equal("ada", r.Spec.Auth.Fields["username"]);
        Assert.Equal("s3cret", r.Spec.Auth.Fields["password"]);
    }

    // Important 5
    [Fact]
    public void SecretVariable_WithoutVaultValue_IsUndefined()
    {
        var vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var store = new WorkspaceStore(ws, vault);
        var c = store.CreateCollection("C");
        var r = store.CreateRequest(c, "R");
        var env = new EnvironmentDef { Slug = "prod", Name = "Prod", Variables = [new VariableDef("token", "", Secret: true)] };
        var scopes = VariableScopes.Build(ws, r, env, new LocalState(), vault);
        Assert.False(scopes.Environment.ContainsKey("token"));
        Assert.True(VariableResolver.Resolve("Bearer {{token}}", scopes).HasUnresolved);
    }

    // Important 6
    [Fact]
    public void SecretVariable_CurrentValueComesFromVault()
    {
        var vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var store = new WorkspaceStore(ws, vault);
        var r = store.CreateRequest(store.CreateCollection("C"), "R");
        var env = new EnvironmentDef { Slug = "prod", Name = "Prod", Variables = [new VariableDef("token", "", Secret: true)] };
        vault.Set(SecretKeys.Env("prod", "token"), "initial");
        vault.Set(SecretKeys.Current(VariableScopes.EnvStateId("prod"), "token"), "mine");
        var scopes = VariableScopes.Build(ws, r, env, new LocalState(), vault);
        Assert.Equal("mine", scopes.Environment["token"]);
    }

    // Important 7
    [Theory]
    [InlineData("line1\r\nline2")]
    [InlineData("a\n\n  b  \n")]
    [InlineData("-----BEGIN KEY-----\nAAA\n-----END KEY-----\n")]
    public void RowsAndVariables_KeepMultilineValuesExactly(string value)
    {
        var spec = new RequestSpec { Name = "n" };
        spec.Body.Mode = BodyMode.UrlEncoded;
        spec.Body.UrlEncoded.Add(new KeyValueRow("k", value));
        spec.Headers.Add(new KeyValueRow("X", value));
        var back = RequestFileCodec.Read(RequestFileCodec.Write(spec, "r").Text, _ => null);
        Assert.Equal(value, back.Body.UrlEncoded[0].Value);
        Assert.Equal(value, back.Headers[0].Value);

        var env = new EnvironmentDef { Slug = "e", Name = "E", Variables = [new VariableDef("pem", value)] };
        Assert.Equal(value, EnvironmentFileCodec.Read("e", EnvironmentFileCodec.Write(env)).Variables[0].Value);

        var form = new RequestSpec { Name = "f" };
        form.Body.Mode = BodyMode.FormData;
        form.Body.FormData.Add(new FormRow("k", value));
        Assert.Equal(value, RequestFileCodec.Read(RequestFileCodec.Write(form, "f").Text, _ => null).Body.FormData[0].Value);
    }

    // Important 8
    [Fact]
    public void History_AppendsAndCountsWithoutReparsing()
    {
        var store = new HistoryStore(_dir.File("h"));
        var day = DateOnly.FromDateTime(DateTime.Now);
        for (var i = 0; i < 3; i++)
            store.Add(new HistoryEntry(DateTimeOffset.Now, "GET", $"http://a/{i}", 200, 1, 1, null, new RequestSpec { Url = $"http://a/{i}" }, "body"));
        Assert.Equal(3, store.CountFor(day));
        Assert.Equal(["http://a/0", "http://a/1", "http://a/2"], store.Day(day).Select(e => e.Url));
    }

    // Important 3 (preparer side)
    [Fact]
    public void Prepare_EmptyMethod_IsPreparationError()
    {
        var spec = new RequestSpec { Method = "", Url = "http://a.test/" };
        var ctx = new RequestContext(spec, new AuthSpec { Type = "none" }, "", new VariableScopes(),
            SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path);
        Assert.Throws<RequestPreparationException>(() => RequestPreparer.Prepare(ctx));
    }

    // Important 3 (store side)
    [Fact]
    public void RenameCollection_OntoExistingFolder_PicksFreeSlug()
    {
        var vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var store = new WorkspaceStore(ws, vault);
        Directory.CreateDirectory(Path.Combine(ws.Root, "collections", "taken"));
        var c = store.CreateCollection("C");
        store.Rename(c, "Taken");
        Assert.Equal("taken-2", c.Slug);
    }
}

public class RedirectReviewTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();
    readonly CookieJar _jar = new();
    readonly HttpEngine _engine;

    public RedirectReviewTests(TestServer server)
    {
        _server = server;
        _engine = new HttpEngine(_jar, _dir.File("tmp"));
    }

    public void Dispose()
    {
        _engine.Dispose();
        _dir.Dispose();
    }

    Task<ResponseResult> Send(RequestSpec spec, AuthSpec? auth = null) =>
        _engine.SendAsync(RequestPreparer.Prepare(new RequestContext(spec, auth ?? new AuthSpec { Type = "none" }, "x", new VariableScopes(),
            SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path)), spec.Settings, default);

    [Fact]
    public async Task Redirect_StoresIntermediateCookies()
    {
        var r = await Send(new RequestSpec { Url = _server.Url + "/login-redirect" });
        Assert.Equal(200, r.Status);
        var echo = JsonDocument.Parse(r.Body!.ReadText()).RootElement;
        Assert.Equal("session=xyz", echo.GetProperty("headers").GetProperty("Cookie").GetString());
    }

    [Fact]
    public async Task Redirect_CrossOrigin_DropsAuthorizationAndCookies()
    {
        _jar.Store(new Uri(_server.Url), ["sid=secret"]);
        var target = _server.Url.Replace("127.0.0.1", "localhost") + "/echo";
        var auth = new AuthSpec { Type = "bearer" };
        auth.Fields["token"] = "t0k";
        var r = await Send(new RequestSpec { Url = _server.Url + "/redirect-to?url=" + Uri.EscapeDataString(target) }, auth);
        var headers = JsonDocument.Parse(r.Body!.ReadText()).RootElement.GetProperty("headers");
        Assert.False(headers.TryGetProperty("Authorization", out _));
        Assert.False(headers.TryGetProperty("Cookie", out _));
    }

    [Fact]
    public async Task Redirect_SameOrigin_KeepsAuthorization()
    {
        var auth = new AuthSpec { Type = "bearer" };
        auth.Fields["token"] = "t0k";
        var r = await Send(new RequestSpec { Url = _server.Url + "/redirect" }, auth);
        Assert.Equal("Bearer t0k", JsonDocument.Parse(r.Body!.ReadText()).RootElement.GetProperty("headers").GetProperty("Authorization").GetString());
    }

    [Fact]
    public async Task Redirect_303_ChangesToGet_307_KeepsMethod()
    {
        var post = new RequestSpec { Method = "POST", Url = _server.Url + "/redirect-code/303" };
        post.Body.Mode = BodyMode.Raw;
        post.Body.Raw = "x";
        Assert.Equal("GET", JsonDocument.Parse((await Send(post)).Body!.ReadText()).RootElement.GetProperty("method").GetString());
        post.Url = _server.Url + "/redirect-code/307";
        var kept = JsonDocument.Parse((await Send(post)).Body!.ReadText()).RootElement;
        Assert.Equal("POST", kept.GetProperty("method").GetString());
        Assert.Equal("x", kept.GetProperty("body").GetString());
    }

    [Fact]
    public async Task Redirect_Loop_Stops()
    {
        var r = await Send(new RequestSpec { Url = _server.Url + "/loop" });
        Assert.Equal(ErrorKind.Protocol, r.ErrorKind);
        Assert.Contains("redirect", r.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
