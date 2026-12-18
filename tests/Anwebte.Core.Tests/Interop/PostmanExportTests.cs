using System.Text.Json;
using Anwebte.Core.Interop;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Interop;

public class PostmanExportTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    static string Fixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Interop", "fixtures", "postman-sample.json"));

    WorkspaceStore NewStore(string name)
    {
        var vault = SecretVault.Load(_dir.File(name + ".bin"), new FakeProtector());
        return new WorkspaceStore(WorkspaceStore.Create(_dir.File(name), "W"), vault);
    }

    static object Shape(WorkspaceItem item) => item switch
    {
        RequestItem r => new
        {
            r.Name, r.Spec.Method, r.Spec.Url, Params = string.Join("|", r.Spec.Params), Path = string.Join("|", r.Spec.PathVariables),
            Headers = string.Join("|", r.Spec.Headers), r.Spec.Body.Mode, r.Spec.Body.Raw, r.Spec.Body.Language,
            Form = string.Join("|", r.Spec.Body.FormData), Encoded = string.Join("|", r.Spec.Body.UrlEncoded), r.Spec.Body.GraphQLQuery,
            Auth = r.Spec.Auth.Type, AuthFields = string.Join("|", r.Spec.Auth.Fields.Select(f => f.Key + "=" + f.Value)),
            r.Spec.Scripts.Pre, r.Spec.Scripts.Test, r.Spec.Description,
        },
        FolderItem f => new
        {
            f.Name, Auth = f.Auth.Type, Vars = string.Join("|", f.Variables.Select(v => v.Key)), f.Scripts.Pre, f.Description,
            Children = string.Join("\n", f.Children.Select(c => JsonSerializer.Serialize(Shape(c)))),
        },
        _ => new { },
    };

    [Fact]
    public void Postman_RoundTrip_Fixtures()
    {
        var a = NewStore("a");
        PostmanImporter.Import(Fixture(), a);
        var json = PostmanExporter.ExportCollection(a.Workspace.Collections.Single(), a, includeSecrets: true);
        var b = NewStore("b");
        PostmanImporter.Import(json, b);
        var left = WorkspaceStore.Open(a.Workspace.Root).Collections.Single();
        var right = WorkspaceStore.Open(b.Workspace.Root).Collections.Single();
        // Vaulted values come back from the vault on export, so both sides hold the same literals.
        Assert.Equal(JsonSerializer.Serialize(Shape(Hydrate(left, a))), JsonSerializer.Serialize(Shape(Hydrate(right, b))));
        var list = (RequestItem)right.Children[1];
        Assert.Single(b.Examples(list));
    }

    static FolderItem Hydrate(FolderItem f, WorkspaceStore store)
    {
        foreach (var item in new WorkspaceItem[] { f }.Concat(f.Descendants()))
        {
            var auth = item switch { RequestItem r => r.Spec.Auth, FolderItem x => x.Auth, _ => null };
            if (auth is null) continue;
            foreach (var k in auth.VaultFields.Where(k => !auth.Fields.ContainsKey(k)))
                auth.Fields[k] = store.Vault.Get(SecretKeys.Auth(item.RelativePath, k)) ?? "";
            auth.VaultFields.Clear();
            var sorted = auth.Fields.OrderBy(k => k.Key).ToList();
            auth.Fields.Clear();
            foreach (var (k, v) in sorted) auth.Fields[k] = v;
        }
        return f;
    }

    [Fact]
    public void Export_OmitsSecretsByDefault()
    {
        var a = NewStore("a");
        PostmanImporter.Import(Fixture(), a);
        var json = PostmanExporter.ExportCollection(a.Workspace.Collections.Single(), a, includeSecrets: false);
        foreach (var secret in new[] { "hunter2", "k-secret", "aws-secret", "csecret", "sk_live_123" })
            Assert.DoesNotContain(secret, json);
        Assert.Contains("{{token}}", json);
        Assert.Contains("https://schema.getpostman.com/json/collection/v2.1.0/collection.json", json);
    }

    [Fact]
    public void Export_Environment()
    {
        var a = NewStore("a");
        var env = a.CreateEnvironment("Prod");
        env.Variables.Add(new VariableDef("base", "https://prod"));
        env.Variables.Add(new VariableDef("token", "t0k", Secret: true));
        a.SaveEnvironment(env);
        var without = PostmanExporter.ExportEnvironment(env, a, includeSecrets: false);
        Assert.DoesNotContain("t0k", without);
        var with = PostmanExporter.ExportEnvironment(env, a, includeSecrets: true);
        Assert.Contains("t0k", with);
        Assert.Equal(ImportKind.PostmanEnvironment, PostmanImporter.Detect(with));
    }
}
