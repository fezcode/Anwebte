using System.Text.Json.Nodes;
using Anwebte.Core.Interop;
using Anwebte.Core.Interop.OpenApi;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.OpenApi;

public class OpenApiImportTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "OpenApi", "fixtures");

    public OpenApiImportTests() => _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());
    public void Dispose() => _dir.Dispose();

    WorkspaceStore Store()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        return new WorkspaceStore(ws, _vault);
    }

    static RequestItem Req(FolderItem f, string name) => f.Descendants().OfType<RequestItem>().Single(r => r.Name == name);

    [Fact]
    public void OpenApi_Import_Petstore30()
    {
        var store = Store();
        var report = Importers.ImportFile(Path.Combine(Fixtures, "petstore.yaml"), store);
        Assert.Contains("4 requests", report.Summary());
        var c = Assert.Single(store.Workspace.Collections);
        Assert.Equal("Petstore", c.Name);
        Assert.Contains("**sample**", c.Description);
        Assert.Equal("https://api.petstore.example/v1", c.Variables.Single(v => v.Key == "baseUrl").Value);
        var pets = c.Children.OfType<FolderItem>().Single(f => f.Name == "pets");
        Assert.Equal("Everything about pets", pets.Description);

        var list = Req(c, "List pets");
        Assert.Equal(("GET", "{{baseUrl}}/pets"), (list.Spec.Method, list.Spec.Url));
        Assert.Contains(list.Spec.Params, p => p.Key == "limit" && p.Value == "20");
        Assert.Contains(list.Spec.Headers, h => h.Key == "X-Trace" && h.Value == "abc");
        Assert.Equal("GET /pets", list.Spec.Operation);
        var example = Assert.Single(store.Examples(list));
        Assert.Equal(200, example.Status);
        Assert.Contains("Rex", example.Body);

        var get = Req(c, "Get a pet");
        Assert.Equal("{{baseUrl}}/pets/:petId", get.Spec.Url);
        Assert.Contains(get.Spec.PathVariables, p => p.Key == "petId" && p.Value == "7");

        var create = Req(c, "Create a pet");
        Assert.Equal(BodyMode.Raw, create.Spec.Body.Mode);
        var body = JsonNode.Parse(create.Spec.Body.Raw)!;
        Assert.Equal("Rex", body["name"]!.GetValue<string>());
        Assert.NotNull(body["born"]);

        // Global bearer security on the collection; an operation with security: [] has none.
        Assert.Equal("bearer", c.Auth.Type);
        Assert.Equal("noauth", Req(c, "health").Spec.Auth.Type);
        Assert.Equal("inherit", list.Spec.Auth.Type);
    }

    [Fact]
    public void OpenApi_Import_Swagger20()
    {
        var store = Store();
        Importers.ImportFile(Path.Combine(Fixtures, "swagger.json"), store);
        var c = Assert.Single(store.Workspace.Collections);
        Assert.Equal("https://legacy.example/api", c.Variables.Single(v => v.Key == "baseUrl").Value);
        Assert.Equal("apikey", c.Auth.Type);
        Assert.Equal(("X-Api-Key", "header"), (c.Auth.Fields["key"], c.Auth.Fields["in"]));
        var put = Req(c, "updateUser");
        Assert.Equal(("PUT", "{{baseUrl}}/users/:id"), (put.Spec.Method, put.Spec.Url));
        var user = JsonNode.Parse(put.Spec.Body.Raw)!;
        Assert.Equal("admin", user["roles"]![0]!.GetValue<string>());
        Assert.Contains("@", user["email"]!.GetValue<string>());
        var login = Req(c, "login");
        Assert.Equal(BodyMode.UrlEncoded, login.Spec.Body.Mode);
        Assert.Equal(["user", "pass"], login.Spec.Body.UrlEncoded.Select(r => r.Key));
    }

    [Fact]
    public void OpenApi_Import_Variants()
    {
        var store = Store();
        var report = Importers.ImportFile(Path.Combine(Fixtures, "variants.yaml"), store);
        var c = Assert.Single(store.Workspace.Collections);
        Assert.Equal("http://localhost:8080/v2", c.Variables.Single(v => v.Key == "baseUrl").Value);
        // A self-referencing schema stops instead of recursing forever.
        var tree = JsonNode.Parse(Req(c, "postTree").Spec.Body.Raw)!;
        Assert.NotNull(tree["children"]);
        // A local $ref into another file beside the document.
        Assert.Contains("\"sides\": 4", Assert.Single(store.Examples(Req(c, "postTree"))).Body.Replace("\"sides\":4", "\"sides\": 4"));
        var upload = Req(c, "upload");
        Assert.Equal(BodyMode.FormData, upload.Spec.Body.Mode);
        Assert.Contains(upload.Spec.Body.FormData, r => r.Key == "file" && r.Kind == FormRowKind.File);
        Assert.Contains("cat", Assert.Single(store.Examples(Req(c, "choice"))).Body);
        // A remote $ref is never fetched: a note says so.
        Assert.Contains(report.Warnings, w => w.Contains("https://example.com/schemas/x.json"));
    }

    [Fact]
    public void OpenApi_Yaml_Limits()
    {
        var bomb = "openapi: 3.0.0\na: &a [x,x,x,x,x,x,x,x,x]\nb: &b [*a,*a,*a,*a,*a,*a,*a,*a,*a]\nc: &c [*b,*b,*b,*b,*b,*b,*b,*b,*b]\nd: &d [*c,*c,*c,*c,*c,*c,*c,*c,*c]\ne: &e [*d,*d,*d,*d,*d,*d,*d,*d,*d]\nf: &f [*e,*e,*e,*e,*e,*e,*e,*e,*e]\ng: &g [*f,*f,*f,*f,*f,*f,*f,*f,*f]\nh: [*g,*g,*g,*g,*g,*g,*g,*g,*g]\n";
        var e = Assert.Throws<ImportException>(() => OpenApiDocument.Parse(bomb));
        Assert.Contains("too large", e.Message);
        var deep = "openapi: 3.0.0\nx: " + new string('[', 200) + new string(']', 200) + "\n";
        Assert.Contains("too deeply", Assert.Throws<ImportException>(() => OpenApiDocument.Parse(deep)).Message);
        Assert.Contains("5 MB", Assert.Throws<ImportException>(() => OpenApiDocument.Parse("openapi: 3.0.0\nx: '" + new string('a', 6_000_000) + "'")).Message);
        // YAML scalars keep their types.
        var doc = OpenApiDocument.Parse("openapi: 3.0.0\nn: 5\nf: 1.5\nb: true\ns: '5'\nz: null\n").Root;
        Assert.Equal(("5", "1.5", "true", "\"5\"", "null"), (doc["n"]!.ToJsonString(), doc["f"]!.ToJsonString(), doc["b"]!.ToJsonString(), doc["s"]!.ToJsonString(), doc["z"]?.ToJsonString() ?? "null"));
    }

    [Fact]
    public void OpenApi_Auth_Mapping()
    {
        var store = Store();
        var yaml = """
            openapi: 3.0.0
            info: { title: Auths, version: '1' }
            paths:
              /a: { get: { operationId: a, security: [{ basic: [] }], responses: { '200': { description: ok } } } }
              /b: { get: { operationId: b, security: [{ q: [] }], responses: { '200': { description: ok } } } }
              /c: { get: { operationId: c, security: [{ oauth: [read, write] }], responses: { '200': { description: ok } } } }
            components:
              securitySchemes:
                basic: { type: http, scheme: basic }
                q: { type: apiKey, in: query, name: api_key }
                oauth:
                  type: oauth2
                  flows:
                    authorizationCode: { authorizationUrl: 'https://id.example/auth', tokenUrl: 'https://id.example/token', scopes: { read: r, write: w } }
            """;
        var path = _dir.File("auths.yaml");
        File.WriteAllText(path, yaml);
        Importers.ImportFile(path, store);
        var c = store.Workspace.Collections.Single();
        Assert.Equal("basic", Req(c, "a").Spec.Auth.Type);
        var q = Req(c, "b").Spec.Auth;
        Assert.Equal(("apikey", "api_key", "query"), (q.Type, q.Fields["key"], q.Fields["in"]));
        var o = Req(c, "c").Spec.Auth;
        Assert.Equal(("oauth2", "authorization_code", "https://id.example/auth", "https://id.example/token", "read write"),
            (o.Type, o.Fields["grant"], o.Fields["auth_url"], o.Fields["access_token_url"], o.Fields["scope"]));
    }

    [Fact]
    public void OpenApi_LocalRef_InFolderOnly()
    {
        var store = Store();
        var dir = _dir.File("api");
        Directory.CreateDirectory(dir);
        File.WriteAllText(_dir.File("secret.yaml"), "S: { type: object, properties: { stolen: { type: string, example: 'TOP-SECRET' } } }");
        File.WriteAllText(Path.Combine(dir, "api.yaml"), """
            openapi: 3.0.0
            info: { title: Escape, version: '1' }
            paths:
              /x:
                get:
                  operationId: x
                  responses:
                    '200': { description: ok, content: { application/json: { schema: { $ref: '../secret.yaml#/S' } } } }
            """);
        var report = Importers.ImportFile(Path.Combine(dir, "api.yaml"), store);
        Assert.DoesNotContain("TOP-SECRET", string.Concat(store.Examples(Req(store.Workspace.Collections.Single(), "x")).Select(e => e.Body)));
        Assert.Contains(report.Warnings, w => w.Contains("../secret.yaml"));
    }
}
