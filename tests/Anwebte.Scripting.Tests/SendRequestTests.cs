using System.Net;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Scripting.Tests;

public sealed class SendRequestTests : IAsyncLifetime
{
    WebApplication _app = null!;
    string _url = "";
    readonly List<RequestSpec> _sent = new();

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.Map("/token", async (HttpContext c) =>
        {
            var body = await new StreamReader(c.Request.Body).ReadToEndAsync();
            return Results.Json(new { token = "t-" + c.Request.Method + "-" + body.Length, auth = c.Request.Headers.Authorization.ToString() });
        });
        _app.Map("/me", (HttpContext c) => Results.Json(new { user = c.Request.Headers["X-Token"].ToString() }));
        _app.Map("/missing", () => Results.NotFound(new { error = "nope" }));
        await _app.StartAsync();
        _url = _app.Urls.First();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    /// <summary>The host's send: a plain HttpClient here (the pipeline gives scripts the app's engine).</summary>
    async Task<ResponseResult> Send(RequestSpec spec, CancellationToken ct)
    {
        lock (_sent) _sent.Add(spec);
        using var client = new HttpClient();
        using var msg = new HttpRequestMessage(new HttpMethod(spec.Method), spec.Url);
        foreach (var h in spec.Headers.Where(h => h.Enabled)) msg.Headers.TryAddWithoutValidation(h.Key, h.Value);
        if (spec.Body.Mode == BodyMode.Raw) msg.Content = new StringContent(spec.Body.Raw);
        if (spec.Body.Mode == BodyMode.UrlEncoded) msg.Content = new FormUrlEncodedContent(spec.Body.UrlEncoded.Select(r => KeyValuePair.Create(r.Key, r.Value)));
        using var resp = await client.SendAsync(msg, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        return new ResponseResult
        {
            Status = (int)resp.StatusCode, Reason = resp.ReasonPhrase ?? "", Method = spec.Method, ResolvedUrl = spec.Url,
            Headers = resp.Headers.Concat(resp.Content.Headers).SelectMany(h => h.Value.Select(v => KeyValuePair.Create(h.Key, v))).ToList(),
            Body = ResponseBody.FromText(text, resp.Content.Headers.ContentType?.ToString() ?? "text/plain"),
        };
    }

    Task<ScriptOutcome> Run(string source, ScriptContext? ctx = null)
    {
        ctx ??= new ScriptContext { EventName = "prerequest", Request = new RequestSpec { Url = _url + "/me" } };
        ctx.SendRequest ??= Send;
        return new JintScriptEngine().RunAsync(new ScriptRun("pre", source.Replace("BASE", _url)), ctx, CancellationToken.None);
    }

    [Fact]
    public async Task SendRequest_CallbackAndPromise()
    {
        var o = await Run("""
            pm.sendRequest('BASE/token', (err, res) => console.log('cb', err, res.code, res.json().token));
            const res = await pm.sendRequest({ url: 'BASE/token', method: 'POST', header: { Authorization: 'Bearer x' }, body: { mode: 'raw', raw: 'abc' } });
            console.log('promise', res.code, res.json().token, res.json().auth, res.headers.get('content-type'));
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Contains(o.Console, c => c.Text == "cb null 200 t-GET-0");
        Assert.Contains(o.Console, c => c.Text == "promise 200 t-POST-3 Bearer x application/json; charset=utf-8");
    }

    [Fact]
    public async Task SendRequest_Chain()
    {
        var ctx = new ScriptContext { EventName = "prerequest", Request = new RequestSpec { Url = _url + "/me" } };
        var o = await Run("""
            const a = await pm.sendRequest({ url: 'BASE/token', method: 'POST', body: { mode: 'urlencoded', urlencoded: [{ key: 'u', value: 'ada' }] } });
            const b = await pm.sendRequest({ url: 'BASE/me', header: [{ key: 'X-Token', value: a.json().token }] });
            pm.environment.set('me', b.json().user);
            const c = await pm.sendRequest('BASE/missing');
            console.log(c.code, c.json().error);
            """, ctx);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("t-POST-5", ctx.Scopes.Environment["me"]);
        Assert.Equal("404 nope", o.Console.Single().Text);
        Assert.Equal(3, _sent.Count);
    }

    [Fact]
    public async Task SendRequest_ErrorToCallback()
    {
        var ctx = new ScriptContext { EventName = "test", Request = new RequestSpec(), SendRequest = (_, _) => Task.FromResult(new ResponseResult { ErrorKind = ErrorKind.Refused, ErrorMessage = "Connection refused" }) };
        var o = await Run("""
            pm.sendRequest('http://127.0.0.1:1/', (err, res) => {
              pm.test('got an error', () => pm.expect(err).to.be.an('error'));
              console.log(err.message, res);
            });
            try { await pm.sendRequest('http://127.0.0.1:1/'); } catch (e) { console.log('caught', e.message); }
            """, ctx);
        Assert.True(o.Ok, o.Error);
        Assert.Contains(o.Console, c => c.Text == "Connection refused undefined");
        Assert.Contains(o.Console, c => c.Text == "caught Connection refused");
        Assert.True(Assert.Single(ctx.Tests).Passed);
    }

    [Fact]
    public async Task SendRequest_GoesOnlyThroughHostDelegate()
    {
        var o = await Run("await pm.sendRequest({ url: 'BASE/me', method: 'PUT', header: { 'X-A': '1' } });");
        Assert.True(o.Ok, o.Error);
        var spec = Assert.Single(_sent);
        Assert.Equal(("PUT", _url + "/me"), (spec.Method, spec.Url));
        Assert.Contains(spec.Headers, h => h.Key == "X-A" && h.Value == "1");

        var none = new ScriptContext { EventName = "test" };
        var o2 = await new JintScriptEngine().RunAsync(new ScriptRun("t", "try { await pm.sendRequest('http://x.test/'); } catch (e) { console.log(e.message); }"), none, CancellationToken.None);
        Assert.Contains("not available", o2.Console.Single().Text);
    }

    [Fact]
    public async Task SendRequest_TimesOutWithTheScript()
    {
        var ctx = new ScriptContext { EventName = "test", SendRequest = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new ResponseResult(); } };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var o = await new JintScriptEngine(ScriptLimits.Default with { Timeout = TimeSpan.FromMilliseconds(500) })
            .RunAsync(new ScriptRun("t", "pm.sendRequest('http://x.test/', () => {});"), ctx, CancellationToken.None);
        Assert.False(o.Ok);
        Assert.Contains("ran longer than", o.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Cookies_ReadAndJar()
    {
        var jar = new CookieJar();
        jar.Store(new Uri("https://api.example.com/"), ["sid=abc; Path=/", "theme=dark; Path=/"]);
        jar.Store(new Uri("https://other.example.org/"), ["secret=zzz; Path=/"]);
        var ctx = new ScriptContext
        {
            EventName = "test", Cookies = jar, Request = new RequestSpec { Url = "https://api.example.com/users" },
            Response = new ResponseResult { Status = 200, Reason = "OK", ResolvedUrl = "https://api.example.com/users" },
        };
        var o = await Run("""
            console.log(pm.cookies.get('sid'), pm.cookies.has('theme'), JSON.stringify(pm.cookies.toObject()));
            const jar = pm.cookies.jar();
            jar.set('https://api.example.com', 'added', 'v1', (err) => console.log('set', err));
            jar.get('https://api.example.com', 'added', (err, v) => console.log('get', err, v));
            jar.unset('https://api.example.com', 'theme', (err) => console.log('unset', err));
            jar.getAll('https://api.example.com', (err, all) => console.log('all', all.map(c => c.name).sort().join(',')));
            jar.get('https://other.example.org', 'secret', (err, v) => console.log('other', err && err.message, v));
            """, ctx);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("abc true {\"sid\":\"abc\",\"theme\":\"dark\"}", o.Console[0].Text);
        Assert.Contains(o.Console, c => c.Text == "set null");
        Assert.Contains(o.Console, c => c.Text == "get null v1");
        Assert.Contains(o.Console, c => c.Text == "all added,sid");
        Assert.Contains(o.Console, c => c.Text.StartsWith("other ") && c.Text.Contains("only the current request's host") && c.Text.EndsWith("undefined"));
        Assert.Contains(jar.All(), c => c.Name == "secret");
    }
}
