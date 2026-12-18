using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Auth;

public class AuthTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;

    public AuthTests() => _vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());

    public void Dispose() => _dir.Dispose();

    HttpRequestMessage Prepare(RequestSpec spec, AuthSpec auth, string owner = "collections/c/r", VariableScopes? scopes = null)
    {
        spec.Url = spec.Url.Length == 0 ? "http://a.test/x" : spec.Url;
        var ctx = new RequestContext(spec, auth, owner, scopes ?? new VariableScopes(), _vault, _dir.Path);
        return RequestPreparer.Prepare(ctx).Message;
    }

    static AuthSpec A(string type, params (string k, string v)[] fields)
    {
        var a = new AuthSpec { Type = type };
        foreach (var (k, v) in fields) a.Fields[k] = v;
        return a;
    }

    [Fact]
    public void Basic_SetsAuthorizationHeader()
    {
        var m = Prepare(new RequestSpec(), A("basic", ("username", "ada"), ("password", "s3cret")));
        Assert.Equal("Basic YWRhOnMzY3JldA==", m.Headers.Authorization!.ToString());
    }

    [Fact]
    public void Basic_ResolvesVariables()
    {
        var scopes = new VariableScopes();
        scopes.Environment["user"] = "ada";
        scopes.Environment["pw"] = "s3cret";
        var m = Prepare(new RequestSpec(), A("basic", ("username", "{{user}}"), ("password", "{{pw}}")), scopes: scopes);
        Assert.Equal("Basic YWRhOnMzY3JldA==", m.Headers.Authorization!.ToString());
    }

    [Fact]
    public void Bearer_FromVault()
    {
        var auth = new AuthSpec { Type = "bearer" };
        auth.VaultFields.Add("token");
        _vault.Set(SecretKeys.Auth("collections/c/r", "token"), "t");
        var m = Prepare(new RequestSpec(), auth);
        Assert.Equal("Bearer t", m.Headers.Authorization!.ToString());
    }

    [Fact]
    public void Bearer_EmptyToken_NoHeader()
    {
        var m = Prepare(new RequestSpec(), A("bearer", ("token", "")));
        Assert.Null(m.Headers.Authorization);
    }

    [Fact]
    public void ApiKey_HeaderAndQuery()
    {
        var h = Prepare(new RequestSpec(), A("apikey", ("key", "X-Api-Key"), ("value", "k1"), ("in", "header")));
        Assert.Equal("k1", h.Headers.GetValues("X-Api-Key").Single());
        var q = Prepare(new RequestSpec { Url = "http://a.test/x?a=1" }, A("apikey", ("key", "api key"), ("value", "k 2"), ("in", "query")));
        Assert.Equal("http://a.test/x?a=1&api%20key=k%202", q.RequestUri!.OriginalString);
    }

    [Fact]
    public void Inherit_WalksToFolderThenCollection()
    {
        var coll = new CollectionItem { Slug = "c", Name = "C", Auth = A("bearer", ("token", "coll")) };
        var folder = new FolderItem { Slug = "f", Name = "F", Parent = coll, Auth = new AuthSpec() };
        var req = new RequestItem { Slug = "r", Parent = folder };
        coll.Children.Add(folder);
        folder.Children.Add(req);
        var (auth, owner) = AuthResolver.Effective(req);
        Assert.Equal("coll", auth.Fields["token"]);
        Assert.Equal("collections/c", owner);
        folder.Auth = A("basic", ("username", "u"));
        (auth, owner) = AuthResolver.Effective(req);
        Assert.Equal("basic", auth.Type);
        Assert.Equal("collections/c/f", owner);
    }

    [Fact]
    public void Inherit_AtCollection_IsNone()
    {
        var coll = new CollectionItem { Slug = "c", Name = "C" };
        var req = new RequestItem { Slug = "r", Parent = coll };
        Assert.Equal("none", AuthResolver.Effective(req).Auth.Type);
    }

    [Fact]
    public void ExplicitAuthorizationHeader_WinsOverAuth()
    {
        var spec = new RequestSpec();
        spec.Headers.Add(new KeyValueRow("Authorization", "Custom abc"));
        var m = Prepare(spec, A("bearer", ("token", "t")));
        Assert.Equal("Custom abc", m.Headers.Authorization!.ToString());
    }

    [Fact]
    public void Types_ListsSupported() =>
        Assert.Equal(["inherit", "none", "basic", "bearer", "apikey"], AuthResolver.Types.Take(5));
}

public class AuthMixedValueTests
{
    [Fact]
    public void Bearer_MixedLiteralAndVariable_Resolves()
    {
        using var dir = new TempDir();
        var vault = SecretVault.Load(dir.File("v.bin"), new FakeProtector());
        var scopes = new VariableScopes();
        scopes.Environment["x"] = "42";
        var auth = new AuthSpec { Type = "bearer" };
        auth.Fields["token"] = "abc-{{x}}";
        var spec = new RequestSpec { Url = "http://a.test/" };
        var m = RequestPreparer.Prepare(new RequestContext(spec, auth, "collections/c/r", scopes, vault, dir.Path)).Message;
        Assert.Equal("Bearer abc-42", m.Headers.Authorization!.ToString());
    }
}
