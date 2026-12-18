using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Network;
using Anwebte.Core.State;
using Anwebte.Core.Tests.Http;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Network;

/// <summary>A tiny forward proxy: absolute-form HTTP and CONNECT tunnels, optional Basic proxy auth. Logs request lines.</summary>
public sealed class TestProxy : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource _cts = new();
    public ConcurrentQueue<string> Log { get; } = new();
    public string? RequiredAuth { get; set; }
    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    public TestProxy()
    {
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = Task.Run(() => Handle(client));
        }
    }

    async Task Handle(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        var head = await ReadHead(stream);
        if (head.Length == 0) return;
        var lines = head.Split("\r\n");
        var parts = lines[0].Split(' ');
        Log.Enqueue(lines[0] + (lines.Any(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase)) ? " [auth]" : ""));
        if (RequiredAuth is not null && !lines.Any(l => l.Equals("Proxy-Authorization: Basic " + RequiredAuth, StringComparison.OrdinalIgnoreCase)))
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"p\"\r\nContent-Length: 0\r\n\r\n"));
            // keep the connection for the retry
            head = await ReadHead(stream);
            if (head.Length == 0) return;
            lines = head.Split("\r\n");
            parts = lines[0].Split(' ');
            Log.Enqueue(lines[0] + (lines.Any(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase)) ? " [auth]" : ""));
        }
        if (parts[0] == "CONNECT")
        {
            var hp = parts[1].Split(':');
            using var upstream = new TcpClient();
            await upstream.ConnectAsync(hp[0], int.Parse(hp[1]));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"));
            var up = upstream.GetStream();
            await Task.WhenAny(stream.CopyToAsync(up), up.CopyToAsync(stream));
            return;
        }
        var target = new Uri(parts[1]);
        using var server = new TcpClient();
        await server.ConnectAsync(target.Host, target.Port);
        var s = server.GetStream();
        var rewritten = new StringBuilder($"{parts[0]} {target.PathAndQuery} {parts[2]}\r\n");
        foreach (var l in lines.Skip(1).Where(l => l.Length > 0 && !l.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase)))
            rewritten.Append(l).Append("\r\n");
        rewritten.Append("Connection: close\r\n\r\n");
        await s.WriteAsync(Encoding.ASCII.GetBytes(rewritten.ToString()));
        var upload = stream.CopyToAsync(s);
        await s.CopyToAsync(stream);
    }

    static async Task<string> ReadHead(NetworkStream stream)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one) == 0) return "";
            buffer.Add(one[0]);
            if (buffer.Count >= 4 && buffer[^1] == '\n' && buffer[^2] == '\r' && buffer[^3] == '\n' && buffer[^4] == '\r')
                return Encoding.ASCII.GetString(buffer.ToArray(), 0, buffer.Count - 4);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
    }
}

public class ProxyTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();
    readonly TestProxy _proxy = new();

    public ProxyTests(TestServer server) => _server = server;

    public void Dispose()
    {
        _proxy.Dispose();
        _dir.Dispose();
    }

    async Task<ResponseResult> Send(string url, ProxySettings proxy, bool useProxy = true)
    {
        using var engine = new HttpEngine(new CookieJar(), _dir.File("tmp")) { Network = NetworkProfile.Empty with { Proxy = proxy } };
        var spec = new RequestSpec { Url = url };
        spec.Settings.VerifyTls = false;
        spec.Settings.UseProxy = useProxy;
        return await engine.SendAsync(RequestPreparer.Prepare(new RequestContext(spec, new AuthSpec { Type = "none" }, "", new VariableScopes(),
            SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path)), spec.Settings, default);
    }

    [Fact]
    public async Task Custom_ForwardsHttp()
    {
        var r = await Send(_server.Url + "/echo", new ProxySettings(ProxyMode.Custom, _proxy.Url));
        Assert.Equal(200, r.Status);
        Assert.Contains(_proxy.Log, l => l.StartsWith("GET " + _server.Url + "/echo"));
    }

    [Fact]
    public async Task Custom_TunnelsHttps()
    {
        var r = await Send(_server.HttpsUrl + "/echo", new ProxySettings(ProxyMode.Custom, HttpsProxy: _proxy.Url));
        Assert.Equal(200, r.Status);
        Assert.Contains(_proxy.Log, l => l.StartsWith("CONNECT 127.0.0.1:" + new Uri(_server.HttpsUrl).Port));
    }

    [Fact]
    public async Task ProxyAuth_SendsCredentials()
    {
        _proxy.RequiredAuth = Convert.ToBase64String(Encoding.ASCII.GetBytes("pu:pp"));
        var r = await Send(_server.Url + "/echo", new ProxySettings(ProxyMode.Custom, _proxy.Url, Username: "pu", Password: "pp"));
        Assert.Equal(200, r.Status);
        Assert.Contains(_proxy.Log, l => l.EndsWith("[auth]"));
    }

    [Fact]
    public async Task RequestOptOut_SkipsProxy()
    {
        var r = await Send(_server.Url + "/echo", new ProxySettings(ProxyMode.Custom, _proxy.Url), useProxy: false);
        Assert.Equal(200, r.Status);
        Assert.Empty(_proxy.Log);
    }

    [Fact]
    public async Task Bypass_SkipsMatchingHost()
    {
        var r = await Send(_server.Url + "/echo", new ProxySettings(ProxyMode.Custom, _proxy.Url, Bypass: "127.0.0.1"));
        Assert.Equal(200, r.Status);
        Assert.Empty(_proxy.Log);
    }

    [Theory]
    [InlineData("http://api.example.com/", "example.com", true)]
    [InlineData("http://example.com/", ".example.com", true)]
    [InlineData("http://notexample.com/", "example.com", false)]
    [InlineData("http://anything/", "*", true)]
    [InlineData("http://api.example.com:8080/", "api.example.com:8080", true)]
    [InlineData("http://api.example.com:9090/", "api.example.com:8080", false)]
    [InlineData("http://10.1.2.3/", "10.0.0.0/8", true)]
    [InlineData("http://11.1.2.3/", "10.0.0.0/8", false)]
    [InlineData("http://192.168.1.5/", "192.168.1.5", true)]
    [InlineData("http://intranet/", "<local>", true)]
    [InlineData("http://intranet.corp/", "<local>", false)]
    [InlineData("http://b.test/", "a.test, b.test; c.test", true)]
    public void Bypass_Patterns(string url, string bypass, bool expected) =>
        Assert.Equal(expected, ProxyBypass.Matches(new Uri(url), bypass));

    [Fact]
    public void Environment_ReadsVariables()
    {
        var env = new Dictionary<string, string?> { ["HTTPS_PROXY"] = "http://p:3128", ["no_proxy"] = "internal.test" };
        var s = ProxyConfig.FromEnvironment(k => env.GetValueOrDefault(k));
        Assert.Equal("http://p:3128", s.HttpsProxy);
        Assert.Equal("internal.test", s.Bypass);
    }
}
