using System.Net;
using System.Net.Sockets;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Mock.Tests;

public sealed class MockTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "anwebte-mock-tests", Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    sealed class NoProtector : ISecretProtector { public byte[] Protect(byte[] p) => p; public byte[] Unprotect(byte[] c) => c; }

    static int FreePort() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }

    static MockCandidate C(string name, string method, string url, int status = 200, string body = "{}", string? requestBody = null) =>
        MockCandidate.From(name, method, url, new ExampleSpec { Name = name, Status = status, Body = body, Language = "json" }, requestBody);

    static MockRequest Call(string method, string pathAndQuery, string body = "", params (string, string)[] headers)
    {
        var q = pathAndQuery.IndexOf('?');
        var path = q < 0 ? pathAndQuery : pathAndQuery[..q];
        var query = q < 0 ? [] : pathAndQuery[(q + 1)..].Split('&').Select(p => p.Split('=')).Select(p => new KeyValuePair<string, string>(p[0], p.Length > 1 ? p[1] : "")).ToList();
        return new MockRequest(method, path, query, headers.ToDictionary(h => h.Item1, h => h.Item2, StringComparer.OrdinalIgnoreCase), body);
    }

    [Fact]
    public void Mock_Matching_Rules()
    {
        var candidates = new[]
        {
            C("any user", "GET", "{{baseUrl}}/users/:id"),
            C("user 7", "GET", "{{baseUrl}}/users/7"),
            C("user 7 not found", "GET", "{{baseUrl}}/users/7", 404),
            C("list page 2", "GET", "https://api.example/users?page=2"),
            C("list", "GET", "https://api.example/users"),
            C("create ada", "POST", "{{baseUrl}}/users", 201, requestBody: "{\"name\":\"ada\"}"),
            C("create", "POST", "{{baseUrl}}/users", 201),
            C("braces", "DELETE", "{{baseUrl}}/users/{id}/{{other}}"),
        };
        string? Name(MockRequest r) => MockMatcher.Match(r, candidates)?.Candidate.Name;
        Assert.Equal("user 7", Name(Call("GET", "/users/7")));                       // literal beats a variable; 2xx beats 404
        Assert.Equal("any user", Name(Call("GET", "/users/42")));
        Assert.Equal("user 7 not found", Name(Call("GET", "/users/7", "", ("x-mock-response-code", "404"))));
        Assert.Equal("any user", Name(Call("GET", "/users/7", "", ("x-mock-response-name", "Any User"))));
        Assert.Equal("list page 2", Name(Call("GET", "/users?page=2")));
        Assert.Equal("list", Name(Call("GET", "/users")));
        Assert.Equal("create ada", Name(Call("POST", "/users", "{ \"name\": \"ada\" }")));
        Assert.Equal("create", Name(Call("POST", "/users", "{\"name\":\"bob\"}")));
        Assert.Equal("braces", Name(Call("DELETE", "/users/1/2")));
        Assert.Null(Name(Call("PUT", "/users/1")));
        Assert.Null(Name(Call("GET", "/users/1/extra")));
        Assert.Null(Name(Call("GET", "/users/7", "", ("x-mock-response-name", "nope"))));
    }

    (WorkspaceStore Store, CollectionItem C) Workspace()
    {
        var store = new WorkspaceStore(WorkspaceStore.Create(Path.Combine(_dir, "ws" + Guid.NewGuid().ToString("N")[..6]), "W"), SecretVault.Load(Path.Combine(_dir, "v.bin"), new NoProtector()));
        var c = store.CreateCollection("Users");
        var get = store.CreateRequest(c, "Get user", new RequestSpec { Url = "{{baseUrl}}/users/:id" });
        store.SaveExample(get, new ExampleSpec { Name = "ok", Status = 200, Headers = [new KeyValueRow("Content-Type", "application/json"), new KeyValueRow("X-Mocked", "yes")], Body = "{\"id\":1,\"token\":\"t0k-xyz\"}", Language = "json" });
        return (store, c);
    }

    [Fact]
    public async Task Mock_Serves_Examples()
    {
        var (store, c) = Workspace();
        var port = FreePort();
        await using var server = new MockServer(new MockDef("m", c.Slug, port), () => MockCandidate.FromCollection(c, store));
        await server.StartAsync();
        Assert.Equal($"http://127.0.0.1:{port}", server.Url);
        using var http = new HttpClient();
        var r = await http.GetAsync(server.Url + "/users/5");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("yes", r.Headers.GetValues("X-Mocked").Single());
        Assert.Contains("\"id\":1", await r.Content.ReadAsStringAsync());
        var miss = await http.GetAsync(server.Url + "/nothing");
        Assert.Equal(HttpStatusCode.NotFound, miss.StatusCode);
        Assert.Contains("No saved example matches GET /nothing", await miss.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Mock_PortInUse_AndRestart()
    {
        var (store, c) = Workspace();
        using var holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        var taken = ((IPEndPoint)holder.LocalEndpoint).Port;
        await using (var blocked = new MockServer(new MockDef("m", c.Slug, taken), () => MockCandidate.FromCollection(c, store)))
            Assert.Contains($"{taken}", (await Assert.ThrowsAsync<MockException>(() => blocked.StartAsync())).Message);
        var port = FreePort();
        await using var server = new MockServer(new MockDef("m", c.Slug, port), () => MockCandidate.FromCollection(c, store));
        await server.StartAsync();
        await server.StopAsync();
        Assert.False(server.IsRunning);
        await server.StartAsync();
        using var http = new HttpClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(server.Url + "/users/1")).StatusCode);
    }

    [Fact]
    public async Task Mock_Delay_And_Log()
    {
        var (store, c) = Workspace();
        await using var server = new MockServer(new MockDef("m", c.Slug, FreePort(), DelayMs: 300), () => MockCandidate.FromCollection(c, store));
        await server.StartAsync();
        using var http = new HttpClient();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await http.GetAsync(server.Url + "/users/9?x=1");
        Assert.True(sw.ElapsedMilliseconds >= 280, $"{sw.ElapsedMilliseconds} ms");
        var call = Assert.Single(server.Log.Snapshot());
        Assert.Equal(("GET", "/users/9?x=1", 200, "Get user / ok"), (call.Method, call.Path, call.Status, call.Matched));
    }

    [Fact]
    public async Task Mock_Log_Bounded_And_Masked()
    {
        var (store, c) = Workspace();
        var mask = new Anwebte.Core.Run.SecretMask();
        mask.Add("t0k-xyz");
        await using var server = new MockServer(new MockDef("m", c.Slug, FreePort()), () => MockCandidate.FromCollection(c, store), () => mask);
        await server.StartAsync();
        using var http = new HttpClient();
        for (var i = 0; i < MockLog.Capacity + 20; i++) await http.PostAsync(server.Url + "/users/1", new StringContent(new string('a', 100_000)));
        var log = server.Log.Snapshot();
        Assert.Equal(MockLog.Capacity, log.Count);
        Assert.All(log, l => Assert.True(l.RequestBody.Length <= MockLog.MaxBody + 1));
        Assert.DoesNotContain(log, l => l.ResponseBody.Contains("t0k-xyz"));
    }
}
