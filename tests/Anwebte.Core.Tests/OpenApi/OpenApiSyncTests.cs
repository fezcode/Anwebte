using System.Text.Json.Nodes;
using Anwebte.Core.Http;
using Anwebte.Core.Interop;
using Anwebte.Core.Interop.OpenApi;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.OpenApi;

public class OpenApiSyncTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "OpenApi", "fixtures");

    public OpenApiSyncTests() => _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());
    public void Dispose() => _dir.Dispose();

    (WorkspaceStore Store, string Api) Imported()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var store = new WorkspaceStore(ws, _vault);
        var api = Path.Combine(ws.Root, "api", "petstore.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(api)!);
        File.Copy(Path.Combine(Fixtures, "petstore.yaml"), api);
        Importers.ImportFile(api, store);
        return (store, api);
    }

    static RequestItem Op(FolderItem c, string operation) => c.Descendants().OfType<RequestItem>().Single(r => r.Spec.Operation == operation);

    [Fact]
    public void OpenApi_Sync_KeepsEdits()
    {
        var (store, api) = Imported();
        var c = store.Workspace.Collections.Single();
        Assert.Equal("api/petstore.yaml", c.OpenApi);
        // The user edits the list request's URL and a header; the create request's body stays generated.
        var list = Op(c, "GET /pets");
        list.Spec.Url = "{{baseUrl}}/pets?mine=1";
        list.Spec.Headers = [new KeyValueRow("X-Trace", "mine")];
        list.Spec.Scripts.Test = "pm.test('kept', () => {});";
        store.Save(list);
        var create = Op(c, "POST /pets");
        create.Spec.Description = "my notes";
        store.Save(create);

        // The API changes: a new query parameter on list, a new body field on create.
        File.WriteAllText(api, File.ReadAllText(api)
            .Replace("        - name: limit\n", "        - name: offset\n          in: query\n          schema: { type: integer, example: 5 }\n        - name: limit\n")
            .Replace("        tag: { type: string }\n", "        tag: { type: string }\n        color: { type: string, example: brown }\n"));
        var report = OpenApiSync.Sync(c, store, OpenApiDocument.Load(api));
        Assert.True(report.Updated >= 2, report.Summary());

        list = Op(store.Workspace.Collections.Single(), "GET /pets");
        Assert.Equal("{{baseUrl}}/pets?mine=1", list.Spec.Url);
        Assert.Equal("mine", list.Spec.Headers.Single().Value);
        Assert.Equal("pm.test('kept', () => {});", list.Spec.Scripts.Test);
        Assert.Contains(list.Spec.Params, p => p.Key == "offset");           // untouched params: updated
        create = Op(store.Workspace.Collections.Single(), "POST /pets");
        Assert.Equal("brown", JsonNode.Parse(create.Spec.Body.Raw)!["color"]!.GetValue<string>());
        Assert.Equal("my notes", create.Spec.Description);
        Assert.Contains("kept", report.Summary());
    }

    [Fact]
    public void OpenApi_Sync_AddsAndMarksRemoved()
    {
        var (store, api) = Imported();
        var c = store.Workspace.Collections.Single();
        var text = File.ReadAllText(api).Replace("  /health:\n    get:\n      operationId: health\n      security: []\n      responses:\n        '200': { description: OK }\n", "")
            + "";
        text = text.Replace("components:\n", "  /owners:\n    get:\n      tags: [pets]\n      operationId: listOwners\n      summary: List owners\n      responses:\n        '200': { description: ok }\ncomponents:\n");
        File.WriteAllText(api, text);
        var report = OpenApiSync.Sync(c, store, OpenApiDocument.Load(api));
        Assert.Equal((1, 1), (report.Added, report.Removed));
        c = store.Workspace.Collections.Single();
        Assert.NotNull(Op(c, "GET /owners"));
        var health = Op(c, "GET /health");
        Assert.Contains("Removed from the API", health.Spec.Description);
        // Syncing again changes nothing more and does not mark twice.
        var again = OpenApiSync.Sync(c, store, OpenApiDocument.Load(api));
        Assert.Equal((0, 0), (again.Added, again.Removed));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Op(store.Workspace.Collections.Single(), "GET /health").Spec.Description, "Removed from the API"));
    }

    [Fact]
    public void Contract_Response_Violations()
    {
        var (store, _) = Imported();
        var c = store.Workspace.Collections.Single();
        var contracts = new ContractCheck(store.Workspace.Root);
        ResponseResult R(int status, string body) => new() { Status = status, Body = ResponseBody.FromText(body, "application/json"), Headers = [new("Content-Type", "application/json")] };
        var get = Op(c, "GET /pets/{petId}");

        var good = contracts.For(get, R(200, """{ "id": 1, "name": "Rex" }"""))!;
        Assert.NotNull(good.Schema);
        Assert.Null(good.Failure);
        var schema = JsonNode.Parse(good.Schema!)!;
        Assert.DoesNotContain("$ref", schema.ToJsonString());                   // inlined for ajv
        Assert.Contains("name", schema.ToJsonString());

        var undocumented = contracts.For(get, R(418, "{}"))!;
        Assert.Contains("418", undocumented.Failure);
        Assert.Contains("GET /pets/{petId}", undocumented.Name);
        var noBody = contracts.For(get, R(404, ""))!;
        Assert.Null(noBody.Failure);
        Assert.Null(noBody.Schema);
        // A request from an unlinked collection, or without an operation, has no contract.
        var plain = store.CreateRequest(store.CreateCollection("Other"), "x", new RequestSpec { Url = "http://x" });
        Assert.Null(contracts.For(plain, R(200, "{}")));
    }

    [Fact]
    public void OpenApi_Export_RoundTrip()
    {
        var (store, _) = Imported();
        var c = store.Workspace.Collections.Single();
        var exported = OpenApiExporter.Export(c, store);
        var doc = JsonNode.Parse(exported)!;
        Assert.Equal("3.1.0", doc["openapi"]!.GetValue<string>());
        Assert.Equal("https://api.petstore.example/v1", doc["servers"]![0]!["url"]!.GetValue<string>());
        Assert.NotNull(doc["paths"]!["/pets/{petId}"]!["get"]);
        Assert.NotNull(doc["components"]!["securitySchemes"]!["bearerAuth"]);
        Assert.DoesNotContain("{{", exported);
        var path = _dir.File("exported.json");
        File.WriteAllText(path, exported);
        var ws2 = WorkspaceStore.Create(_dir.File("ws2"), "W2");
        var store2 = new WorkspaceStore(ws2, _vault);
        Importers.ImportFile(path, store2);
        var ops = c.Descendants().OfType<RequestItem>().Select(r => r.Spec.Operation).Order().ToList();
        var back = store2.Workspace.Collections.Single().Descendants().OfType<RequestItem>().Select(r => r.Spec.Operation).Order().ToList();
        Assert.Equal(ops, back);
    }
}
