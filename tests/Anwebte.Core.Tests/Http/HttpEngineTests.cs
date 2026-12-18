using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Http;

public class HttpEngineTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();
    readonly CookieJar _jar = new();
    readonly HttpEngine _engine;

    public HttpEngineTests(TestServer server)
    {
        _server = server;
        _engine = new HttpEngine(_jar, _dir.File("tmp"));
    }

    public void Dispose()
    {
        _engine.Dispose();
        _dir.Dispose();
    }

    RequestContext Ctx(RequestSpec spec, VariableScopes? scopes = null)
    {
        scopes ??= new VariableScopes();
        scopes.Environment.TryAdd("base", _server.Url);
        return new RequestContext(spec, new AuthSpec { Type = "none" }, "", scopes,
            SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path);
    }

    async Task<ResponseResult> Send(RequestSpec spec, VariableScopes? scopes = null, CancellationToken ct = default) =>
        await _engine.SendAsync(RequestPreparer.Prepare(Ctx(spec, scopes)), spec.Settings, ct);

    static JsonElement Json(ResponseResult r) => JsonDocument.Parse(r.Body!.ReadText()).RootElement;

    [Fact]
    public void Prepare_PathVariablesParamsAndHeaders()
    {
        var spec = new RequestSpec { Url = "{{base}}/users/:id" };
        spec.PathVariables.Add(new KeyValueRow("id", "42"));
        spec.Params.Add(new KeyValueRow("include", "profile"));
        spec.Headers.Add(new KeyValueRow("X-Trace", "{{trace}}"));
        var scopes = new VariableScopes();
        scopes.Environment["trace"] = "t-1";
        var p = RequestPreparer.Prepare(Ctx(spec, scopes));
        Assert.Equal(_server.Url + "/users/42?include=profile", p.ResolvedUrl);
        Assert.Equal("t-1", p.Message.Headers.GetValues("X-Trace").Single());
        Assert.StartsWith("ANWEBTE/", p.Message.Headers.UserAgent.ToString());
    }

    [Fact]
    public void Prepare_DisabledRowsSkipped()
    {
        var spec = new RequestSpec { Url = "{{base}}/echo" };
        spec.Params.Add(new KeyValueRow("a", "1"));
        spec.Params.Add(new KeyValueRow("b", "2", Enabled: false));
        spec.Headers.Add(new KeyValueRow("X-Off", "1", Enabled: false));
        var p = RequestPreparer.Prepare(Ctx(spec));
        Assert.EndsWith("/echo?a=1", p.ResolvedUrl);
        Assert.False(p.Message.Headers.Contains("X-Off"));
    }

    [Fact]
    public void Prepare_UrlQueryKeptWhenNoParamsTable()
    {
        var p = RequestPreparer.Prepare(Ctx(new RequestSpec { Url = "{{base}}/echo?x=1&y=a%20b" }));
        Assert.EndsWith("/echo?x=1&y=a%20b", p.ResolvedUrl);
    }

    [Fact]
    public void Prepare_AddsHttpSchemeWhenMissing()
    {
        var p = RequestPreparer.Prepare(Ctx(new RequestSpec { Url = "localhost:1/x" }));
        Assert.Equal("http://localhost:1/x", p.ResolvedUrl);
    }

    [Theory]
    [InlineData(BodyMode.Raw, "application/json", "{\"a\":1}")]
    [InlineData(BodyMode.UrlEncoded, "application/x-www-form-urlencoded", "a=1&b=x%20y")]
    [InlineData(BodyMode.GraphQL, "application/json", "{\"query\":\"{ me }\",\"variables\":{\"v\":1}}")]
    [InlineData(BodyMode.Binary, "application/octet-stream", "BIN")]
    public async Task Prepare_BodyModes(BodyMode mode, string contentType, string expectedBody)
    {
        File.WriteAllText(_dir.File("blob.bin"), "BIN");
        var spec = new RequestSpec { Method = "POST", Url = "{{base}}/echo" };
        spec.Body.Mode = mode;
        spec.Body.Raw = "{\"a\":1}";
        spec.Body.UrlEncoded.Add(new KeyValueRow("a", "1"));
        spec.Body.UrlEncoded.Add(new KeyValueRow("b", "x y"));
        spec.Body.GraphQLQuery = "{ me }";
        spec.Body.GraphQLVariables = "{\"v\":1}";
        spec.Body.BinaryFile = "blob.bin";
        var r = await Send(spec);
        var echo = Json(r);
        Assert.StartsWith(contentType, echo.GetProperty("headers").GetProperty("Content-Type").GetString());
        Assert.Equal(expectedBody, echo.GetProperty("body").GetString());
    }

    [Fact]
    public async Task Prepare_FormData_TextAndFile()
    {
        File.WriteAllText(_dir.File("a.txt"), "FILEDATA");
        var spec = new RequestSpec { Method = "POST", Url = "{{base}}/echo" };
        spec.Body.Mode = BodyMode.FormData;
        spec.Body.FormData.Add(new FormRow("name", "ada"));
        spec.Body.FormData.Add(new FormRow("doc", "a.txt", FormRowKind.File));
        var echo = Json(await Send(spec));
        Assert.StartsWith("multipart/form-data; boundary=", echo.GetProperty("headers").GetProperty("Content-Type").GetString());
        var body = echo.GetProperty("body").GetString()!;
        Assert.Contains("name=name", body);
        Assert.Contains("ada", body);
        Assert.Contains("filename=a.txt", body);
        Assert.Contains("FILEDATA", body);
    }

    [Fact]
    public async Task Prepare_RawJsonSetsContentTypeUnlessOverridden()
    {
        var spec = new RequestSpec { Method = "POST", Url = "{{base}}/echo" };
        spec.Body.Mode = BodyMode.Raw;
        spec.Body.Language = RawLanguage.Xml;
        spec.Body.Raw = "<a/>";
        Assert.StartsWith("application/xml", Json(await Send(spec)).GetProperty("headers").GetProperty("Content-Type").GetString());
        spec.Headers.Add(new KeyValueRow("Content-Type", "text/custom"));
        Assert.Equal("text/custom", Json(await Send(spec)).GetProperty("headers").GetProperty("Content-Type").GetString());
    }

    [Fact]
    public async Task Prepare_UndefinedVariableSentLiterally()
    {
        var spec = new RequestSpec { Url = "{{base}}/echo" };
        spec.Headers.Add(new KeyValueRow("X", "{{nope}}"));
        var p = RequestPreparer.Prepare(Ctx(spec));
        Assert.Equal("nope", Assert.Single(p.Unresolved).Name);
        var r = await _engine.SendAsync(p, spec.Settings, default);
        Assert.Equal("{{nope}}", Json(r).GetProperty("headers").GetProperty("X").GetString());
    }

    [Fact]
    public async Task Send_ReturnsStatusHeadersBodyTimings()
    {
        var r = await Send(new RequestSpec { Url = "{{base}}/echo" });
        Assert.Equal(ErrorKind.None, r.ErrorKind);
        Assert.Equal(200, r.Status);
        Assert.Equal("OK", r.Reason);
        Assert.Contains(r.Headers, h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));
        Assert.True(r.Timings.Total > TimeSpan.Zero);
        Assert.True(r.Timings.Wait > TimeSpan.Zero);
        Assert.Equal("GET", Json(r).GetProperty("method").GetString());
    }

    [Fact]
    public async Task Send_StatusCodes()
    {
        var r = await Send(new RequestSpec { Url = "{{base}}/status/503" });
        Assert.Equal(503, r.Status);
        Assert.Equal(ErrorKind.None, r.ErrorKind);
    }

    [Fact]
    public async Task Send_ErrorKinds()
    {
        _engine.Resolve = (host, _) => host == "no-such-host.invalid"
            ? Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound))
            : Dns.GetHostAddressesAsync(host);
        var dns = await Send(new RequestSpec { Url = "http://no-such-host.invalid/" });
        Assert.Equal(ErrorKind.Dns, dns.ErrorKind);
        Assert.Null(dns.Status);

        // Bound but not listening: connections are refused, and no other test's server can take the port meanwhile.
        using var holder = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        holder.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)holder.LocalEndPoint!).Port;
        var refused = await Send(new RequestSpec { Url = $"http://127.0.0.1:{port}/" });
        Assert.Equal(ErrorKind.Refused, refused.ErrorKind);

        var slow = new RequestSpec { Url = "{{base}}/slow/3000" };
        slow.Settings.TimeoutMs = 200;
        Assert.Equal(ErrorKind.Timeout, (await Send(slow)).ErrorKind);

        using var cts = new CancellationTokenSource(150);
        Assert.Equal(ErrorKind.Cancelled, (await Send(new RequestSpec { Url = "{{base}}/slow/3000" }, ct: cts.Token)).ErrorKind);

        var tls = await Send(new RequestSpec { Url = _server.HttpsUrl + "/echo" });
        Assert.Equal(ErrorKind.Tls, tls.ErrorKind);
        Assert.False(string.IsNullOrEmpty(tls.ErrorMessage));
    }

    [Fact]
    public async Task Send_VerifyTlsOff_AllowsSelfSigned_AndMeasuresTls()
    {
        var spec = new RequestSpec { Url = _server.HttpsUrl + "/echo" };
        spec.Settings.VerifyTls = false;
        using var fresh = new HttpEngine(_jar, _dir.File("tmp2"));
        var r = await fresh.SendAsync(RequestPreparer.Prepare(Ctx(spec)), spec.Settings, default);
        Assert.Equal(200, r.Status);
        Assert.True(r.Timings.Connect > TimeSpan.Zero);
        Assert.True(r.Timings.Tls > TimeSpan.Zero);
    }

    [Fact]
    public async Task Send_LargeBody_Spools()
    {
        var r = await Send(new RequestSpec { Url = "{{base}}/big/5" });
        var body = r.Body!;
        Assert.True(body.IsSpooled);
        Assert.Equal(5L * 1024 * 1024, body.Length);
        Assert.True(File.Exists(body.FilePath));
        Assert.Equal("xxxxx", body.ReadText(5));
        var path = body.FilePath!;
        body.Dispose();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Send_SmallBody_InMemory()
    {
        var r = await Send(new RequestSpec { Url = "{{base}}/echo" });
        Assert.False(r.Body!.IsSpooled);
        Assert.False(r.Body.IsBinary);
    }

    [Fact]
    public async Task Send_MaxResponseBytes_Truncates()
    {
        var spec = new RequestSpec { Url = "{{base}}/big/2" };
        spec.Settings.MaxResponseBytes = 1000;
        var r = await Send(spec);
        Assert.Equal(1000, r.Body!.Length);
        Assert.True(r.Body.Truncated);
    }

    [Fact]
    public async Task Send_DecodesCompressionAndCharset()
    {
        Assert.Equal("hello gzip ünicode", (await Send(new RequestSpec { Url = "{{base}}/gzip" })).Body!.ReadText());
        Assert.Equal("hello brotli", (await Send(new RequestSpec { Url = "{{base}}/br" })).Body!.ReadText());
        Assert.Equal("café", (await Send(new RequestSpec { Url = "{{base}}/latin1" })).Body!.ReadText());
    }

    [Fact]
    public async Task Send_Binary_Detected()
    {
        var r = await Send(new RequestSpec { Url = "{{base}}/binary" });
        Assert.True(r.Body!.IsBinary);
        Assert.Equal(new byte[] { 0, 1, 2, 3 }, r.Body.Head(4));
    }

    [Fact]
    public async Task Send_CookiesStoredAndSent()
    {
        await Send(new RequestSpec { Url = "{{base}}/set-cookie" });
        var withCookies = Json(await Send(new RequestSpec { Url = "{{base}}/echo" }));
        Assert.Equal("sid=abc", withCookies.GetProperty("headers").GetProperty("Cookie").GetString());
        var spec = new RequestSpec { Url = "{{base}}/echo" };
        spec.Settings.UseCookies = false;
        Assert.False(Json(await Send(spec)).GetProperty("headers").TryGetProperty("Cookie", out _));
    }

    [Fact]
    public async Task Send_FollowRedirectsSetting()
    {
        var spec = new RequestSpec { Url = "{{base}}/redirect" };
        spec.Settings.FollowRedirects = false;
        Assert.Equal(302, (await Send(spec)).Status);
        spec.Settings.FollowRedirects = true;
        Assert.Equal(200, (await Send(spec)).Status);
    }

    [Fact]
    public async Task Send_Http2()
    {
        var spec = new RequestSpec { Url = _server.HttpsUrl + "/echo" };
        spec.Settings.VerifyTls = false;
        spec.Settings.HttpVersion = "2";
        var r = await Send(spec);
        Assert.Equal(new Version(2, 0), r.HttpVersion);
    }
}
