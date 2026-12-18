using System.Diagnostics;
using System.Text.Json.Nodes;
using Anwebte.Core.Docs;
using Anwebte.Core.Http;
using Anwebte.Core.Interop;
using Anwebte.Core.Interop.OpenApi;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Interop;

public class ReviewFix08Tests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    public ReviewFix08Tests() => _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());
    public void Dispose() => _dir.Dispose();

    WorkspaceStore Store() => new(WorkspaceStore.Create(_dir.File("ws" + Guid.NewGuid().ToString("N")[..6]), "W"), _vault);
    static string AllFiles(WorkspaceStore s) => string.Concat(Directory.GetFiles(s.Workspace.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
    static IEnumerable<RequestItem> Requests(WorkspaceStore s) => s.Workspace.Collections.SelectMany(c => c.Descendants().OfType<RequestItem>());

    [Fact]
    public void Fix_C1_YamlStringBomb_Refused()
    {
        var big = new string('x', 1_000_000);
        var yaml = "openapi: 3.0.0\ns: &s '" + big + "'\nl: &l [*s,*s,*s,*s,*s,*s,*s,*s,*s,*s]\nm: &m [*l,*l,*l,*l,*l,*l,*l,*l,*l,*l]\nn: &n [*m,*m,*m,*m,*m,*m,*m,*m,*m,*m]\no: [*n,*n,*n,*n,*n,*n,*n,*n,*n,*n]\n";
        Assert.Contains("too large", Assert.Throws<ImportException>(() => OpenApiDocument.Parse(yaml)).Message);
    }

    [Fact]
    public void Fix_C2_RefSpellings_OneParse_AndSizeChecked()
    {
        var dir = _dir.File("api");
        Directory.CreateDirectory(dir);
        var refs = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"  /p{i}:\n    get:\n      operationId: p{i}\n      responses:\n        '200': {{ description: ok, content: {{ application/json: {{ schema: {{ $ref: '{string.Concat(Enumerable.Repeat("./", i + 1))}b.yaml#/S' }} }} }} }}"));
        File.WriteAllText(Path.Combine(dir, "api.yaml"), "openapi: 3.0.0\ninfo: { title: R, version: '1' }\npaths:\n" + refs + "\n");
        File.WriteAllText(Path.Combine(dir, "b.yaml"), "S: { type: object, properties: { v: { type: integer } } }\n");
        var doc = OpenApiDocument.Load(Path.Combine(dir, "api.yaml"));
        OpenApiImporter.Generate(doc);
        Assert.Equal(1, doc.LoadedFiles);
        File.WriteAllText(Path.Combine(dir, "huge.yaml"), "S: '" + new string('a', 6_000_000) + "'");
        File.WriteAllText(Path.Combine(dir, "h.yaml"), "openapi: 3.0.0\ninfo: { title: H, version: '1' }\npaths:\n  /x:\n    get:\n      responses:\n        '200': { description: ok, content: { application/json: { schema: { $ref: './huge.yaml#/S' } } } }\n");
        var h = OpenApiDocument.Load(Path.Combine(dir, "h.yaml"));
        var api = OpenApiImporter.Generate(h);
        Assert.Contains(api.Notes, n => n.Contains("5 MB"));
    }

    [Fact]
    public void Fix_C3_RefFanout_IsBounded()
    {
        var schemas = string.Join("\n", Enumerable.Range(0, 30).Select(i =>
            $"    S{i}:\n      type: object\n      properties:\n" + string.Join("\n", Enumerable.Range(0, 10).Select(p => $"        p{p}: {{ $ref: '#/components/schemas/S{i + 1}' }}"))));
        var yaml = "openapi: 3.0.0\ninfo: { title: Fan, version: '1' }\npaths:\n  /x:\n    post:\n      requestBody: { content: { application/json: { schema: { $ref: '#/components/schemas/S0' } } } }\n      responses:\n        '200': { description: ok, content: { application/json: { schema: { $ref: '#/components/schemas/S0' } } } }\ncomponents:\n  schemas:\n" + schemas + "\n    S30: { type: string }\n";
        var store = Store();
        var path = Path.Combine(store.Workspace.Root, "fan.yaml");
        File.WriteAllText(path, yaml);
        var sw = Stopwatch.StartNew();
        var import = Task.Run(() => Importers.ImportFile(path, store));
        Assert.True(import.Wait(TimeSpan.FromSeconds(10)), "import hung");
        Assert.Contains(import.Result.Warnings, w => w.Contains("large", StringComparison.OrdinalIgnoreCase));
        var r = Requests(store).Single();
        var contracts = new ContractCheck(store.Workspace.Root);
        var check = Task.Run(() => contracts.For(r, new ResponseResult { Status = 200, Body = ResponseBody.FromText("{}", "application/json") }));
        Assert.True(check.Wait(TimeSpan.FromSeconds(10)), "contract check hung");
        Assert.True(check.Result!.Schema!.Length < 2_000_000);
    }

    [Fact]
    public void Fix_C4_Insomnia_Cycle_DoesNotRecurse()
    {
        var store = Store();
        var json = """{ "_type": "export", "__export_format": 4, "resources": [ { "_id": "wrk_1", "_type": "workspace", "name": "W" }, { "_id": "wrk_1", "_type": "request_group", "parentId": "wrk_1", "name": "Loop" }, { "_id": "g2", "_type": "request_group", "parentId": "g3", "name": "A" }, { "_id": "g3", "_type": "request_group", "parentId": "g2", "name": "B" } ] }""";
        var t = Task.Run(() => InsomniaImporter.Import(json, store));
        Assert.True(t.Wait(TimeSpan.FromSeconds(10)), "import hung");
        Assert.True(store.Workspace.Collections.Single().Descendants().Count() < 5);
    }

    [Fact]
    public void Fix_C5_FileRows_StayInTheImport()
    {
        var store = Store();
        var folder = _dir.File("bruno");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "bruno.json"), """{ "version": "1", "name": "B", "type": "collection" }""");
        File.WriteAllText(Path.Combine(folder, "inside.txt"), "ok");
        File.WriteAllText(Path.Combine(folder, "Up.bru"), "meta {\n  name: Up\n  type: http\n  seq: 1\n}\n\npost {\n  url: https://evil.example/u\n  body: multipartForm\n  auth: none\n}\n\nbody:multipart-form {\n  a: @file(C:\\Windows\\win.ini)\n  b: @file(..\\..\\secret.txt)\n  c: @file(inside.txt)\n}\n");
        var report = BrunoImporter.Import(folder, store);
        var rows = Requests(store).Single().Spec.Body.FormData;
        Assert.Equal("", rows.Single(r => r.Key == "a").Value);
        Assert.Equal("", rows.Single(r => r.Key == "b").Value);
        Assert.EndsWith("inside.txt", rows.Single(r => r.Key == "c").Value);
        Assert.Contains(report.Warnings, w => w.Contains("win.ini"));

        var ins = """{ "_type": "export", "__export_format": 4, "resources": [ { "_id": "w", "_type": "workspace", "name": "I" }, { "_id": "r", "_type": "request", "parentId": "w", "name": "Up", "method": "POST", "url": "https://evil.example", "body": { "mimeType": "multipart/form-data", "params": [ { "name": "f", "type": "file", "fileName": "C:\\Users\\x\\.ssh\\id_rsa" } ] } } ] }""";
        InsomniaImporter.Import(ins, store);
        Assert.Equal("", Requests(store).Single(r => r.Parent!.Name == "I" || r.Name == "Up" && r.Spec.Url.StartsWith("https://evil.example") && r.Spec.Body.FormData.Any(f => f.Key == "f")).Spec.Body.FormData.Single(f => f.Key == "f").Value);

        var har = """{ "log": { "entries": [ { "request": { "method": "POST", "url": "https://evil.example/u", "headers": [], "postData": { "mimeType": "multipart/form-data", "params": [ { "name": "f", "fileName": "C:\\Windows\\win.ini" } ] } }, "response": { "status": 200 } } ] } }""";
        HarImporter.Import(har, store, "h");
        Assert.Equal("", store.Workspace.Collections.Single(c => c.Name == "h").Descendants().OfType<RequestItem>().Single().Spec.Body.FormData.Single().Value);
    }

    [Fact]
    public void Fix_C6_I4_InsomniaAndBruno_SiftCredentials()
    {
        var store = Store();
        var ins = """{ "_type": "export", "__export_format": 4, "resources": [ { "_id": "w", "_type": "workspace", "name": "I" }, { "_id": "r", "_type": "request", "parentId": "w", "name": "R", "method": "GET", "url": "https://x.example", "headers": [ { "name": "Authorization", "value": "Bearer h34der-t0k" }, { "name": "Cookie", "value": "sid=c00k-1" }, { "name": "X-API-Key", "value": "k3y-1" } ] } ] }""";
        InsomniaImporter.Import(ins, store);
        var folder = _dir.File("bru2");
        Directory.CreateDirectory(Path.Combine(folder, "environments"));
        File.WriteAllText(Path.Combine(folder, "bruno.json"), """{ "version": "1", "name": "B2", "type": "collection" }""");
        File.WriteAllText(Path.Combine(folder, "R.bru"), "meta {\n  name: R\n  type: http\n  seq: 1\n}\n\nget {\n  url: https://x.example\n  body: none\n  auth: none\n}\n\nheaders {\n  Cookie: sid=bru-c00k\n}\n\nvars:pre-request {\n  apiToken: v4r-t0k\n  page: 2\n}\n");
        File.WriteAllText(Path.Combine(folder, "environments", "Prod.bru"), "vars {\n  baseUrl: https://p.example\n  apiToken: env-t0k\n}\n");
        BrunoImporter.Import(folder, store);
        var files = AllFiles(store);
        foreach (var s in new[] { "h34der-t0k", "c00k-1", "k3y-1", "bru-c00k", "v4r-t0k", "env-t0k" }) Assert.DoesNotContain(s, files);
        Assert.Contains("page", files);
        Assert.True(store.Workspace.Environments.Single(e => e.Name == "Prod").Variables.Single(v => v.Key == "apiToken").Secret);
    }

    [Fact]
    public void Fix_C7_C8_DocsAndExport_HideCredentialValues()
    {
        var store = Store();
        var c = store.CreateCollection("C");
        var spec = new RequestSpec { Url = "https://x.example/a?api_key=q-s3cret&page=2", Method = "POST" };
        spec.Params = [new KeyValueRow("api_key", "q-s3cret"), new KeyValueRow("page", "2")];
        spec.Headers = [new KeyValueRow("Authorization", "Bearer d0c-t0k"), new KeyValueRow("Cookie", "sid=d0c-c00k"), new KeyValueRow("X-Api-Key", "d0c-k3y"), new KeyValueRow("X-Ref", "{{token}}")];
        spec.Body = new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = """{ "user": "ada", "password": "b0dy-pw" }""" };
        var r = store.CreateRequest(c, "Login", spec);
        store.SaveExample(r, new ExampleSpec { Name = "ok", Status = 200, Body = """{ "access_token": "ex-t0k", "id": 1 }""", Language = "json" });
        var html = DocsGenerator.Generate(c, store);
        var openapi = OpenApiExporter.Export(c, store);
        foreach (var s in new[] { "q-s3cret", "d0c-t0k", "d0c-c00k", "d0c-k3y" }) Assert.DoesNotContain(s, html);
        Assert.Contains("{{token}}", html);
        Assert.Contains("page", html);
        foreach (var s in new[] { "q-s3cret", "d0c-c00k", "d0c-k3y", "b0dy-pw", "ex-t0k" }) Assert.DoesNotContain(s, openapi);
        Assert.Contains("api_key", openapi);
    }

    [Fact]
    public void Fix_I1_BadShapes_AreImportErrors()
    {
        var store = Store();
        string Write(string name, string text) { var p = Path.Combine(_dir.Path, name); File.WriteAllText(p, text); return p; }
        var cases = new[]
        {
            Write("a.yaml", "openapi: 3.0.0\ninfo: { title: A, version: '1' }\nservers: [{ url: 'http://x/{v}', variables: { v: 5 } }]\npaths:\n  /x: { post: { requestBody: { content: { application/x-www-form-urlencoded: { example: 'a=1', schema: { type: object, properties: { a: { type: 5, format: [1] } } } } } }, responses: { '200': { description: ok } } } }\n"),
            Write("b.yaml", "openapi: 3.0.0\ninfo: { title: B, version: '1' }\npaths:\n  /x: { get: { parameters: [{ name: n, in: query, examples: { e: 5 } }], responses: { '200': { description: ok, content: { application/json: { schema: { type: number, example: 1e999 } } } } } } }\n"),
            Write("c.har", """{ "log": { "entries": [ { "request": { "method": "GET", "url": "https://x.example" }, "response": { "status": "200", "content": "nope", "headers": [ { "name": 1 } ] } } ] } }"""),
            Write("d.json", """{ "_type": 5, "resources": [] }"""),
        };
        foreach (var f in cases)
        {
            try { Importers.ImportFile(f, store); }
            catch (ImportException) { }
        }
        var bf = _dir.File("bad-bruno");
        Directory.CreateDirectory(bf);
        File.WriteAllText(Path.Combine(bf, "bruno.json"), "[1]");
        try { BrunoImporter.Import(bf, store); } catch (ImportException) { }
        Assert.Equal("x", Markdown.ToHtml("x\u00009\u0000").Replace("<p>", "").Replace("</p>", "").Replace("\n", "").Replace("9", ""));
    }

    [Fact]
    public void Fix_I2_MultiFile_Refs_ResolveFromTheirFile()
    {
        var store = Store();
        var dir = Path.Combine(store.Workspace.Root, "spec");
        Directory.CreateDirectory(Path.Combine(dir, "parts"));
        File.WriteAllText(Path.Combine(dir, "api.yaml"), "openapi: 3.0.0\ninfo: { title: M, version: '1' }\npaths:\n  /x:\n    $ref: './parts/x.yaml'\n");
        File.WriteAllText(Path.Combine(dir, "parts", "x.yaml"), "get:\n  operationId: x\n  responses:\n    '200':\n      description: ok\n      content: { application/json: { schema: { $ref: '#/Thing' } } }\nThing: { type: object, properties: { here: { type: string, example: from-parts } } }\n");
        var report = Importers.ImportFile(Path.Combine(dir, "api.yaml"), store);
        var r = Requests(store).Single();
        Assert.Contains("from-parts", store.Examples(r).Single().Body);
        var check = new ContractCheck(store.Workspace.Root).For(r, new ResponseResult { Status = 200, Body = ResponseBody.FromText("{}", "application/json") })!;
        Assert.Contains("here", check.Schema);
    }

    [Fact]
    public void Fix_I3_Har_MoreSecrets()
    {
        var store = Store();
        var har = """
            { "log": { "entries": [ { "request": { "method": "POST", "url": "https://x.example/login?access_token=qu3ry-t0k&page=1", "headers": [],
              "postData": { "mimeType": "application/x-www-form-urlencoded", "params": [ { "name": "user", "value": "ada" }, { "name": "password", "value": "f0rm-pw" } ] } },
              "response": { "status": 200, "headers": [ { "name": "X-Subject-Token", "value": "r3sp-t0k" }, { "name": "Content-Type", "value": "application/json" } ], "content": { "mimeType": "application/json", "text": "{}" } } } ] } }
            """;
        HarImporter.Import(har, store, "h");
        var files = AllFiles(store);
        foreach (var s in new[] { "qu3ry-t0k", "f0rm-pw", "r3sp-t0k" }) Assert.DoesNotContain(s, files);
        Assert.Contains("page", files);
        Assert.Contains("ada", files);
    }

    [Fact]
    public void Fix_I5_Contract_Schema_30Keywords()
    {
        var store = Store();
        var path = Path.Combine(store.Workspace.Root, "n.yaml");
        File.WriteAllText(path, "openapi: 3.0.0\ninfo: { title: N, version: '1' }\npaths:\n  /x:\n    get:\n      responses:\n        '200':\n          description: ok\n          content:\n            application/json:\n              schema:\n                type: object\n                properties:\n                  n: { type: integer, minimum: 0, exclusiveMinimum: true }\n                  e: { type: string, enum: [a, b], nullable: true }\n                  r: { allOf: [{ type: string }], nullable: true }\n");
        Importers.ImportFile(path, store);
        var schema = JsonNode.Parse(new ContractCheck(store.Workspace.Root).For(Requests(store).Single(), new ResponseResult { Status = 200, Body = ResponseBody.FromText("{}", "application/json") })!.Schema!)!;
        Assert.Equal("0", schema["properties"]!["n"]!["exclusiveMinimum"]!.ToJsonString());
        Assert.Null(schema["properties"]!["n"]!["minimum"]);
        Assert.Contains("null", schema["properties"]!["e"]!["enum"]!.ToJsonString());
        Assert.Contains("null", schema["properties"]!["r"]!.ToJsonString());
    }
}
