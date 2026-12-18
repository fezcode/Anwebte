using Anwebte.Core.Interop;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Interop;

public class InsomniaBrunoTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Interop", "fixtures");
    public InsomniaBrunoTests() => _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());
    public void Dispose() => _dir.Dispose();

    WorkspaceStore Store() => new(WorkspaceStore.Create(_dir.File("ws" + Guid.NewGuid().ToString("N")[..6]), "W"), _vault);
    static string AllFiles(WorkspaceStore s) => string.Concat(Directory.GetFiles(s.Workspace.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText));

    [Fact]
    public void Insomnia_Import()
    {
        var store = Store();
        var report = Importers.ImportFile(Path.Combine(Fixtures, "insomnia.json"), store);
        Assert.Contains("3 requests", report.Summary());
        var c = Assert.Single(store.Workspace.Collections);
        Assert.Equal(("Shop API", "The shop"), (c.Name, c.Description));
        var orders = c.Children.OfType<FolderItem>().Single(f => f.Name == "Orders");
        var list = orders.Children.OfType<RequestItem>().Single();
        Assert.Equal(("GET", "{{baseUrl}}/orders"), (list.Spec.Method, list.Spec.Url));
        Assert.Contains(list.Spec.Params, p => p.Key == "status" && p.Value == "open" && p.Enabled);
        Assert.Contains(list.Spec.Params, p => p.Key == "old" && !p.Enabled);
        Assert.Equal("bearer", list.Spec.Auth.Type);
        var create = c.Children.OfType<RequestItem>().Single(r => r.Name == "Create order");
        Assert.Equal("{\"item\": \"{{item}}\"}", create.Spec.Body.Raw);
        Assert.Equal("basic", create.Spec.Auth.Type);
        Assert.Equal(BodyMode.UrlEncoded, c.Children.OfType<RequestItem>().Single(r => r.Name == "Login").Spec.Body.Mode);
        var prod = store.Workspace.Environments.Single(e => e.Name == "Production");
        Assert.Contains(prod.Variables, v => v.Key == "baseUrl" && v.Value == "https://shop.example");
        Assert.True(prod.Variables.Single(v => v.Key == "api_token").Secret);
        // The base environment's values become collection variables.
        Assert.Contains(c.Variables, v => v.Key == "baseUrl");
    }

    [Fact]
    public void Insomnia_Secrets_ToVault()
    {
        var store = Store();
        var report = Importers.ImportFile(Path.Combine(Fixtures, "insomnia.json"), store);
        var files = AllFiles(store);
        foreach (var s in new[] { "ins0mnia-t0ken", "b4sic-pw", "pr0d-t0ken", "jar-c00kie" }) Assert.DoesNotContain(s, files);
        var list = store.Workspace.Collections.Single().Descendants().OfType<RequestItem>().Single(r => r.Name == "List orders");
        Assert.Equal("ins0mnia-t0ken", _vault.Get(SecretKeys.Auth(list.RelativePath, "token")));
        Assert.True(report.SecretsMoved >= 3);
    }

    [Fact]
    public void Bruno_Bru_Parser()
    {
        var bru = BruFile.Parse(File.ReadAllText(Path.Combine(Fixtures, "bruno", "Users", "Create user.bru")));
        Assert.Equal("Create user", bru.Dict("meta")["name"]);
        Assert.Equal("{{baseUrl}}/users?notify=1", bru.Dict("post")["url"]);
        Assert.Equal([("notify", "1", true), ("debug", "true", false)], bru.Pairs("params:query").Select(p => (p.Key, p.Value, p.Enabled)));
        Assert.Contains("\"tags\": [\"a\", \"b\"]", bru.Text("body:json"));
        Assert.StartsWith("{", bru.Text("body:json"));
        Assert.Contains("expect(res.getStatus())", bru.Text("tests"));
        var env = BruFile.Parse(File.ReadAllText(Path.Combine(Fixtures, "bruno", "environments", "Local.bru")));
        Assert.Equal(["apiKey"], env.List("vars:secret"));
        Assert.Throws<ImportException>(() => BruFile.Parse("meta {\n  name: x\n"));
    }

    [Fact]
    public void Bruno_Import_Collection()
    {
        var store = Store();
        var report = BrunoImporter.Import(Path.Combine(Fixtures, "bruno"), store);
        Assert.Contains("3 requests", report.Summary());
        var c = Assert.Single(store.Workspace.Collections);
        Assert.Equal("Bruno Shop", c.Name);
        var users = c.Children.OfType<FolderItem>().Single(f => f.Name == "Users");
        var create = users.Children.OfType<RequestItem>().Single(r => r.Name == "Create user");
        Assert.Equal(("POST", BodyMode.Raw, RawLanguage.Json), (create.Spec.Method, create.Spec.Body.Mode, create.Spec.Body.Language));
        Assert.Contains(create.Spec.Headers, h => h.Key == "X-Old" && !h.Enabled);
        Assert.Equal("bearer", create.Spec.Auth.Type);
        Assert.Contains("Creates a **user**.", create.Spec.Description);
        Assert.Contains("pm.test(\"created\"", create.Spec.Scripts.Test);
        Assert.Contains("pm.response.code", create.Spec.Scripts.Test);
        Assert.Contains("pm.variables.set(\"role\", \"admin\")", create.Spec.Scripts.Pre);
        Assert.DoesNotContain("bru-t0ken-s3cret", AllFiles(store));
        var upload = users.Children.OfType<RequestItem>().Single(r => r.Name == "Upload");
        Assert.Contains(upload.Spec.Body.FormData, f => f.Key == "file" && f.Kind == FormRowKind.File && f.Value.EndsWith("avatar.png"));
        Assert.Equal("inherit", upload.Spec.Auth.Type);
        var local = store.Workspace.Environments.Single(e => e.Name == "Local");
        Assert.Contains(local.Variables, v => v.Key == "baseUrl" && v.Value == "http://localhost:3000");
        Assert.Contains(local.Variables, v => v.Key == "unused" && !v.Enabled);
        Assert.True(local.Variables.Single(v => v.Key == "apiKey").Secret);
        Assert.Contains(report.Warnings, w => w.Contains("translated", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Bruno_Assertions_ToChecks()
    {
        var store = Store();
        BrunoImporter.Import(Path.Combine(Fixtures, "bruno"), store);
        var health = store.Workspace.Collections.Single().Children.OfType<RequestItem>().Single(r => r.Name == "Health");
        Assert.Equal("noauth", health.Spec.Auth.Type);
        Assert.Equal(
            [new Assertion(AssertionSource.Status, "", AssertionOp.Equals, "200"), new Assertion(AssertionSource.JsonPath, "$.ok", AssertionOp.Equals, "true"),
             new Assertion(AssertionSource.Time, "", AssertionOp.LessThan, "500")],
            health.Spec.Assertions);
    }
}
