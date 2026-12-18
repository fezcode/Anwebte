using Anwebte.Core.Interop;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Interop;

public class ImportHardeningTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    readonly WorkspaceStore _store;

    public ImportHardeningTests()
    {
        _vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        _store = new WorkspaceStore(WorkspaceStore.Create(_dir.File("ws"), "W"), _vault);
    }

    public void Dispose() => _dir.Dispose();

    string AllWorkspaceText() => string.Join("\n", Directory.EnumerateFiles(_store.Workspace.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText));

    [Fact]
    public void Import_CredentialHeaders_NeverReachFiles()
    {
        var json = """
            {"info":{"name":"Leaky","schema":"https://schema.getpostman.com/json/collection/v2.1.0/collection.json"},
             "item":[
              {"name":"A","request":{"method":"GET","url":"https://api.example.com/a",
                "header":[{"key":"Authorization","value":"Bearer eyJSECRET1"},{"key":"X-Trace","value":"t"},{"key":"Cookie","value":"sid=SECRET2"}]},
               "response":[{"name":"ok","code":200,"status":"OK","body":"{}",
                 "header":[{"key":"Set-Cookie","value":"sid=SECRET3; Path=/"},{"key":"Content-Type","value":"application/json"}],
                 "originalRequest":{"method":"GET","url":"https://api.example.com/a","header":[{"key":"Authorization","value":"Bearer eyJSECRET4"}]}}]},
              {"name":"B","request":{"method":"GET","url":"https://api.example.com/b",
                "auth":{"type":"basic","basic":[{"key":"username","value":"u"}]},
                "header":[{"key":"x-api-key","value":"SECRET5"},{"key":"Authorization","value":"Bearer {{token}}"}]}}
             ]}
            """;
        var report = PostmanImporter.Import(json, _store);
        var text = AllWorkspaceText();
        foreach (var s in new[] { "SECRET1", "SECRET2", "SECRET3", "SECRET4", "SECRET5" }) Assert.DoesNotContain(s, text);
        Assert.True(report.SecretsMoved >= 1);
        Assert.Contains(report.Warnings, w => w.Contains("x-api-key"));
        var ws = WorkspaceStore.Open(_store.Workspace.Root);
        var a = (RequestItem)ws.Collections[0].Children[0];
        Assert.Equal("bearer", a.Spec.Auth.Type);
        Assert.Equal(["X-Trace"], a.Spec.Headers.Select(h => h.Key));
        var b = (RequestItem)ws.Collections[0].Children[1];
        Assert.Contains(b.Spec.Headers, h => h.Key == "Authorization" && h.Value == "Bearer {{token}}");
        var ex = new WorkspaceStore(ws, _vault).Examples(a).Single();
        Assert.DoesNotContain(ex.Headers, h => h.Key == "Set-Cookie");
    }

    [Fact]
    public void Import_MalformedPieces_DoNotCrash()
    {
        var json = """
            {"info":{"name":"Odd"},"item":[
              {"name":"F","event":["not an object",{"listen":"test","script":"also wrong"}],
               "request":{"method":"POST","url":"https://x.example/f","header":[42,{"key":"A","value":"1"}],
                 "body":{"mode":"formdata","formdata":[{"key":"f","type":"file","src":[]},7,{"key":"t","value":"v"}],"options":"weird"}},
               "response":["bad",{"name":"r","code":"x","header":"nope"}]},
              {"name":"M","request":{"method":"GET; Start-Process calc","url":"https://x.example/m"}}
            ]}
            """;
        var report = PostmanImporter.Import(json, _store);
        Assert.Equal(2, report.Requests);
        var ws = WorkspaceStore.Open(_store.Workspace.Root);
        var f = (RequestItem)ws.Collections[0].Children[0];
        Assert.Equal([("f", "", FormRowKind.File), ("t", "v", FormRowKind.Text)], f.Spec.Body.FormData.Select(r => (r.Key, r.Value, r.Kind)));
        var m = (RequestItem)ws.Collections[0].Children[1];
        Assert.Equal("GET", m.Spec.Method);
        Assert.Contains(report.Warnings, w => w.Contains("Start-Process"));
    }

    [Fact]
    public void Example_RequestNeedingSidecar_RoundTrips()
    {
        var req = new RequestSpec { Method = "POST", Url = "https://x.example" };
        req.Body.Mode = BodyMode.Raw;
        req.Body.Raw = "line one  \r\n\r\n\tline three \r\n";
        req.Scripts.Test = "pm.test('a', () => {});   \r\n";
        var text = ExampleFiles.Write(new ExampleSpec { Name = "e", Body = "{}", Request = req });
        var back = ExampleFiles.Read("e", text).Request!;
        Assert.Equal(req.Body.Raw, back.Body.Raw);
        Assert.Equal(req.Scripts.Test, back.Scripts.Test);
    }
}
