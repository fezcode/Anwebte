using Anwebte.Core.Interop;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Interop;

public class PostmanImportTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    readonly WorkspaceStore _store;

    public PostmanImportTests()
    {
        _vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        _store = new WorkspaceStore(WorkspaceStore.Create(_dir.File("ws"), "W"), _vault);
    }

    public void Dispose() => _dir.Dispose();

    static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Interop", "fixtures", name));

    [Fact]
    public void Postman_ImportsSampleCollection()
    {
        var report = PostmanImporter.Import(Fixture("postman-sample.json"), _store);
        Assert.Equal(1, report.Collections);
        Assert.Equal(1, report.Folders);
        Assert.Equal(8, report.Requests);
        Assert.Equal(1, report.Examples);
        var ws = WorkspaceStore.Open(_store.Workspace.Root);
        var c = ws.Collections.Single();
        Assert.Equal("Users API", c.Name);
        Assert.Equal("Sample collection used by the importer tests.", c.Description);
        Assert.Equal("bearer", c.Auth.Type);
        Assert.Equal("{{token}}", c.Auth.Fields["token"]);
        Assert.Equal("pm.variables.set('ts', Date.now());", c.Scripts.Pre);
        Assert.Equal(["Admin", "List users", "Create user", "Login", "Upload avatar", "GraphQL me", "AWS call", "OAuth call"], c.Children.Select(i => i.Name));

        var admin = (FolderItem)c.Children[0];
        Assert.Equal("basic", admin.Auth.Type);
        var del = (RequestItem)admin.Children[0];
        Assert.Equal("DELETE", del.Spec.Method);
        Assert.Equal("{{base}}/users/:id", del.Spec.Url);
        Assert.Equal([new KeyValueRow("id", "42")], del.Spec.PathVariables);
        Assert.Equal("inherit", del.Spec.Auth.Type);

        var list = (RequestItem)c.Children[1];
        Assert.Equal("{{base}}/users?page=2&size=10", list.Spec.Url);
        Assert.Equal([new KeyValueRow("page", "2"), new KeyValueRow("size", "10", true, "Page size"), new KeyValueRow("sort", "name", false)], list.Spec.Params);
        Assert.Equal(new KeyValueRow("X-Debug", "1", false), list.Spec.Headers[1]);
        Assert.Equal("pm.test(\"200\", function () {\n  pm.response.to.have.status(200);\n});", list.Spec.Scripts.Test);
        Assert.Equal("Lists users.", list.Spec.Description);

        var create = (RequestItem)c.Children[2];
        Assert.Equal("none", create.Spec.Auth.Type);
        Assert.Equal(BodyMode.Raw, create.Spec.Body.Mode);
        Assert.Equal(RawLanguage.Json, create.Spec.Body.Language);
        Assert.Equal("{\n  \"name\": \"Ada\"\n}", create.Spec.Body.Raw);

        Assert.Equal([new KeyValueRow("user", "ada"), new KeyValueRow("pw", "x", false)], ((RequestItem)c.Children[3]).Spec.Body.UrlEncoded);
        Assert.Equal([new FormRow("name", "ada"), new FormRow("file", "/tmp/a.png", FormRowKind.File)], ((RequestItem)c.Children[4]).Spec.Body.FormData);
        var gql = ((RequestItem)c.Children[5]).Spec;
        Assert.Equal(BodyMode.GraphQL, gql.Body.Mode);
        Assert.Equal("{ me { id } }", gql.Body.GraphQLQuery);
        Assert.Equal("apikey", gql.Auth.Type);
        Assert.Equal("X-Api-Key", gql.Auth.Fields["key"]);

        var aws = ((RequestItem)c.Children[6]).Spec;
        Assert.Equal("awsv4", aws.Auth.Type);
        Assert.Equal("AKID", aws.Auth.Fields["access_key"]);
        Assert.Equal("sts", aws.Auth.Fields["service"]);

        var oauth = ((RequestItem)c.Children[7]).Spec;
        Assert.Equal("oauth2", oauth.Auth.Type);
        Assert.Equal("client_credentials", oauth.Auth.Fields["grant"]);
        Assert.Equal("https://auth.example.com/token", oauth.Auth.Fields["access_token_url"]);
        Assert.Equal("cid", oauth.Auth.Fields["client_id"]);
        Assert.Equal("main", oauth.Auth.Fields["token_name"]);

        var ex = Assert.Single(_store.Examples((RequestItem)ws.Find(list.RelativePath)!));
        Assert.Equal("OK", ex.Name);
        Assert.Equal(200, ex.Status);
        Assert.Equal("[{\"id\":1}]", ex.Body);
    }

    [Fact]
    public void Postman_SecretsGoToVault()
    {
        var report = PostmanImporter.Import(Fixture("postman-sample.json"), _store);
        var files = string.Concat(Directory.GetFiles(_store.Workspace.Root, "*.piml", SearchOption.AllDirectories).Select(File.ReadAllText));
        foreach (var secret in new[] { "hunter2", "k-secret", "aws-secret", "csecret", "sk_live_123" })
            Assert.DoesNotContain(secret, files);
        Assert.Equal(5, report.SecretsMoved);
        var c = _store.Workspace.Collections.Single();
        Assert.Equal("hunter2", _vault.Get(SecretKeys.Auth(c.Children[0].RelativePath, "password")));
        Assert.Contains(c.Variables, v => v.Key == "api_secret" && v.Secret);
        Assert.Equal("sk_live_123", _vault.Get(SecretKeys.Var(c.RelativePath, "api_secret")));
    }

    [Fact]
    public void Postman_Environment_And_Globals()
    {
        var env = """{"name":"Staging","values":[{"key":"base","value":"https://staging","enabled":true},{"key":"token","value":"tok","type":"secret","enabled":true},{"key":"off","value":"1","enabled":false}],"_postman_variable_scope":"environment"}""";
        var globals = """{"name":"Globals","values":[{"key":"g","value":"1","enabled":true}],"_postman_variable_scope":"globals"}""";
        Assert.Equal(1, PostmanImporter.Import(env, _store).Environments);
        PostmanImporter.Import(globals, _store);
        var ws = WorkspaceStore.Open(_store.Workspace.Root);
        var staging = ws.Environments.Single();
        Assert.Equal("Staging", staging.Name);
        Assert.Equal([new VariableDef("base", "https://staging"), new VariableDef("token", "", true), new VariableDef("off", "1", false, false)], staging.Variables);
        Assert.Equal("tok", _vault.Get(SecretKeys.Env("staging", "token")));
        Assert.Equal([new VariableDef("g", "1")], ws.Globals);
    }

    [Fact]
    public void Postman_Dump_ImportsEverything()
    {
        var dump = $$"""{"version":1,"collections":[{{Fixture("postman-sample.json")}}],"environments":[{"name":"Prod","values":[{"key":"base","value":"https://prod","enabled":true}]}],"globals":[{"key":"g","value":"2","enabled":true}]}""";
        var report = PostmanImporter.Import(dump, _store);
        Assert.Equal(1, report.Collections);
        Assert.Equal(1, report.Environments);
        Assert.Equal(8, report.Requests);
        Assert.Single(WorkspaceStore.Open(_store.Workspace.Root).Globals);
    }

    [Fact]
    public void Postman_UnknownFormat_IsClearError()
    {
        var e = Assert.Throws<ImportException>(() => PostmanImporter.Import("{\"hello\":1}", _store));
        Assert.Contains("Postman", e.Message);
        Assert.Throws<ImportException>(() => PostmanImporter.Import("not json", _store));
    }

    [Fact]
    public void Postman_Detect()
    {
        Assert.Equal(ImportKind.PostmanCollection, PostmanImporter.Detect(Fixture("postman-sample.json")));
        Assert.Equal(ImportKind.Unknown, PostmanImporter.Detect("[]"));
    }
}
