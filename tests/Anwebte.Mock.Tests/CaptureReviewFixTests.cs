using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Mock.Capture;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Mock.Tests;

public sealed class CaptureReviewFixTests : IAsyncLifetime, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-capture-fix", Guid.NewGuid().ToString("N"));
    WebApplication _app = null!;
    string _url = "";
    sealed class Plain : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.Map("/stream", async (HttpContext c) =>
        {
            c.Response.ContentType = "text/plain";
            await c.Response.WriteAsync("first\n");
            await c.Response.Body.FlushAsync();
            await Task.Delay(2500);
            await c.Response.WriteAsync("second\n");
        });
        _app.Map("/big", async (HttpContext c) =>
        {
            var chunk = new byte[1024 * 1024];
            Array.Fill(chunk, (byte)'x');
            for (var i = 0; i < 20; i++) await c.Response.Body.WriteAsync(chunk);
        });
        await _app.StartAsync();
        _url = _app.Urls.First();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    static int FreePort() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }

    [Fact]
    public async Task Fix_I1_Responses_Streamed_And_RecordCapped()
    {
        await using var proxy = new CaptureProxy(new CaptureOptions(FreePort()));
        await proxy.StartAsync();
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy(proxy.Url), UseProxy = true });
        // The first part arrives before the server finishes (it is not held until the end).
        var sw = Stopwatch.StartNew();
        using (var r = await http.GetAsync(_url + "/stream", HttpCompletionOption.ResponseHeadersRead))
        using (var reader = new StreamReader(await r.Content.ReadAsStreamAsync()))
        {
            Assert.Equal("first", await reader.ReadLineAsync());
            Assert.True(sw.ElapsedMilliseconds < 2000, $"first line after {sw.ElapsedMilliseconds} ms");
            Assert.Equal("second", await reader.ReadLineAsync());
        }
        var big = await http.GetByteArrayAsync(_url + "/big");
        Assert.Equal(20 * 1024 * 1024, big.Length);
        for (var i = 0; i < 100 && proxy.Log.Snapshot().Count < 2; i++) await Task.Delay(20);
        var rec = proxy.Log.Snapshot().Single(e => e.Url.EndsWith("/big"));
        Assert.True(rec.ResponseBody.Length <= 1024 * 1024 + 1, $"{rec.ResponseBody.Length}");
    }

    [Fact]
    public void Fix_I3_Multipart_And_FormResponses_Sifted()
    {
        var store = new WorkspaceStore(WorkspaceStore.Create(Path.Combine(_dir, "ws"), "W"), SecretVault.Load(Path.Combine(_dir, "v.bin"), new Plain()));
        var c = store.CreateCollection("C");
        var multipart = "--XyZ\r\nContent-Disposition: form-data; name=\"user\"\r\n\r\nada\r\n--XyZ\r\nContent-Disposition: form-data; name=\"password\"\r\n\r\nhunt3r2-pw\r\n--XyZ\r\nContent-Disposition: form-data; name=\"avatar\"; filename=\"me.png\"\r\nContent-Type: image/png\r\n\r\nPNGDATA\r\n--XyZ--\r\n";
        var e = new CapturedExchange(DateTimeOffset.Now, "POST", "https://login.example/session", [new("Content-Type", "multipart/form-data; boundary=XyZ")], multipart,
            200, [new("Content-Type", "application/x-www-form-urlencoded")], "access_token=gho_f0rm-t0k&scope=repo", 5, false, null);
        CaptureImport.Save([e], c, store);
        var files = string.Concat(Directory.GetFiles(store.Workspace.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.DoesNotContain("hunt3r2-pw", files);
        Assert.DoesNotContain("gho_f0rm-t0k", files);
        var r = c.Descendants().OfType<RequestItem>().Single();
        Assert.Equal(BodyMode.FormData, r.Spec.Body.Mode);
        Assert.Contains(r.Spec.Body.FormData, f => f.Key == "user" && f.Value == "ada");
        Assert.Contains(r.Spec.Body.FormData, f => f.Key == "avatar" && f.Kind == FormRowKind.File && f.Value == "");
        Assert.Contains("scope=repo", store.Examples(r).Single().Body);
    }
}
