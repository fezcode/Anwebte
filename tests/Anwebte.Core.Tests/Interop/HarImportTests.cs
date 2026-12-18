using Anwebte.Core.Interop;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Interop;

public class HarImportTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    public HarImportTests() => _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());
    public void Dispose() => _dir.Dispose();

    const string Har = """
        {
          "log": {
            "version": "1.2",
            "creator": { "name": "Browser", "version": "1" },
            "entries": [
              {
                "request": {
                  "method": "GET", "url": "https://api.example.com/users?page=2",
                  "headers": [ { "name": "Authorization", "value": "Bearer tok-h4r-secret" }, { "name": "Accept", "value": "application/json" } ],
                  "cookies": []
                },
                "response": {
                  "status": 200, "statusText": "OK",
                  "headers": [ { "name": "Content-Type", "value": "application/json" } ],
                  "content": { "mimeType": "application/json", "text": "{\"users\":[1,2]}" }
                }
              },
              {
                "request": {
                  "method": "POST", "url": "https://api.example.com/login",
                  "headers": [ { "name": "Cookie", "value": "sid=c00kie-s3cret" }, { "name": "X-Api-Key", "value": "k3y-s3cret" }, { "name": "Content-Type", "value": "application/x-www-form-urlencoded" } ],
                  "postData": { "mimeType": "application/x-www-form-urlencoded", "params": [ { "name": "user", "value": "ada" } ] }
                },
                "response": { "status": 302, "statusText": "Found", "headers": [], "content": { "mimeType": "text/html", "text": "" } }
              },
              {
                "request": { "method": "GET", "url": "https://api.example.com/static/logo.png", "headers": [] },
                "response": { "status": 200, "statusText": "OK", "headers": [], "content": { "mimeType": "image/png", "text": "iVBOR", "encoding": "base64" } }
              },
              {
                "request": { "method": "GET", "url": "https://api.example.com/app.js", "headers": [] },
                "response": { "status": 200, "statusText": "OK", "headers": [], "content": { "mimeType": "application/javascript", "text": "x()" } }
              }
            ]
          }
        }
        """;

    (WorkspaceStore Store, ImportReport Report) Import(bool assets = false)
    {
        var store = new WorkspaceStore(WorkspaceStore.Create(_dir.File("ws" + Guid.NewGuid().ToString("N")[..6]), "W"), _vault);
        var path = _dir.File("session.har");
        File.WriteAllText(path, Har);
        var report = assets ? HarImporter.Import(Har, store, "session", includeAssets: true) : Importers.ImportFile(path, store);
        return (store, report);
    }

    [Fact]
    public void Har_Import_Entries()
    {
        var (store, report) = Import();
        Assert.Contains("2 requests", report.Summary());
        var c = Assert.Single(store.Workspace.Collections);
        Assert.Equal("session", c.Name);
        var requests = c.Descendants().OfType<RequestItem>().ToList();
        Assert.Equal(["GET", "POST"], requests.Select(r => r.Spec.Method));
        Assert.Contains(requests[0].Spec.Params, p => p.Key == "page" && p.Value == "2");
        var example = Assert.Single(store.Examples(requests[0]));
        Assert.Equal((200, "{\"users\":[1,2]}"), (example.Status, example.Body));
        Assert.Equal(BodyMode.UrlEncoded, requests[1].Spec.Body.Mode);
    }

    [Fact]
    public void Har_Import_SecretsToVault()
    {
        var (store, report) = Import();
        var c = store.Workspace.Collections.Single();
        var files = string.Concat(Directory.GetFiles(store.Workspace.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        foreach (var secret in new[] { "tok-h4r-secret", "c00kie-s3cret", "k3y-s3cret" }) Assert.DoesNotContain(secret, files);
        var get = c.Descendants().OfType<RequestItem>().First();
        Assert.Equal("bearer", get.Spec.Auth.Type);
        Assert.Equal("tok-h4r-secret", _vault.Get(SecretKeys.Auth(get.RelativePath, "token")));
        var login = c.Descendants().OfType<RequestItem>().Last();
        var cookie = login.Spec.Headers.Single(h => h.Key == "Cookie");
        Assert.StartsWith("{{", cookie.Value);
        var variable = c.Variables.Single(v => "{{" + v.Key + "}}" == cookie.Value);
        Assert.True(variable.Secret);
        Assert.Equal("sid=c00kie-s3cret", _vault.Get(SecretKeys.Var(c.RelativePath, variable.Key)));
        Assert.StartsWith("{{", login.Spec.Headers.Single(h => h.Key == "X-Api-Key").Value);
        Assert.True(report.SecretsMoved >= 3);
    }

    [Fact]
    public void Har_SkipsAssets()
    {
        var (store, report) = Import();
        Assert.DoesNotContain(store.Workspace.Collections.Single().Descendants().OfType<RequestItem>(), r => r.Spec.Url.EndsWith(".png") || r.Spec.Url.EndsWith(".js"));
        Assert.Contains(report.Warnings, w => w.Contains("2 static"));
        var (withAssets, _) = Import(assets: true);
        Assert.Equal(4, withAssets.Workspace.Collections.Single().Descendants().OfType<RequestItem>().Count());
    }
}
