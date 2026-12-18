using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.Variables;

namespace Anwebte.Scripting.Tests;

public class PmTests
{
    static ScriptContext Context(string eventName = "test", ResponseResult? response = null)
    {
        var scopes = new VariableScopes();
        scopes.Global["g"] = "global";
        scopes.Collection["c"] = "collection";
        scopes.Collection["shared"] = "from collection";
        scopes.Environment["base"] = "https://api.example.com";
        scopes.Environment["shared"] = "from environment";
        scopes.Data["row"] = "7";
        var req = new RequestSpec { Method = "POST", Url = "{{base}}/users?page=1" };
        req.Headers.Add(new KeyValueRow("Accept", "application/json"));
        req.Body.Mode = BodyMode.Raw;
        req.Body.Language = RawLanguage.Json;
        req.Body.Raw = "{\"a\":1}";
        return new ScriptContext
        {
            EventName = eventName, EnvironmentName = "Staging", RequestName = "Create user", RequestId = "users/create-user", Iteration = 2, IterationCount = 5,
            Scopes = scopes, Request = req, IterationData = new Dictionary<string, string> { ["row"] = "7" },
            Response = response ?? Response(),
        };
    }

    static ResponseResult Response(int status = 201, string body = "{\"id\":42,\"name\":\"Ada\",\"tags\":[\"x\"]}", string type = "application/json; charset=utf-8") => new()
    {
        Status = status, Reason = status == 201 ? "Created" : "Not Found", Method = "POST", ResolvedUrl = "https://api.example.com/users?page=1",
        Headers = [new("Content-Type", type), new("X-Request-Id", "abc")],
        Body = ResponseBody.FromText(body, type),
        Timings = new Timings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(123)),
    };

    static async Task<(ScriptOutcome Outcome, ScriptContext Context)> Run(string source, ScriptContext? ctx = null)
    {
        ctx ??= Context();
        var o = await new JintScriptEngine().RunAsync(new ScriptRun("Create user / test", source), ctx, CancellationToken.None);
        return (o, ctx);
    }

    [Fact]
    public async Task Pm_Variables_ScopesAndPrecedence()
    {
        var (o, ctx) = await Run("""
            console.log(pm.variables.get('shared'), pm.variables.get('g'), pm.variables.get('row'), pm.variables.get('nope'));
            console.log(pm.environment.get('base'), pm.collectionVariables.get('c'), pm.globals.get('g'), pm.iterationData.get('row'));
            pm.environment.set('token', 'abc');
            pm.collectionVariables.set('n', 5);
            pm.globals.unset('g');
            pm.variables.set('local', {x: 1});
            console.log(pm.variables.get('token'), pm.variables.has('local'), pm.environment.has('nope'), pm.environment.name);
            console.log(pm.variables.replaceIn('{{base}}/v/{{local}}'));
            console.log(JSON.stringify(pm.environment.toObject()));
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("from environment global 7 undefined", o.Console[0].Text);
        Assert.Equal("https://api.example.com collection global 7", o.Console[1].Text);
        Assert.Equal("abc true false Staging", o.Console[2].Text);
        Assert.Equal("https://api.example.com/v/{\"x\":1}", o.Console[3].Text);
        Assert.Contains("\"token\":\"abc\"", o.Console[4].Text);
        Assert.Equal("abc", ctx.Scopes.Environment["token"]);
        Assert.Equal("5", ctx.Scopes.Collection["n"]);
        Assert.False(ctx.Scopes.Global.ContainsKey("g"));
        Assert.Equal(
            [(VariableScope.Environment, "token", "abc", 3), (VariableScope.Collection, "n", "5", 4), (VariableScope.Global, "g", null, 5), (VariableScope.Local, "local", "{\"x\":1}", 6)],
            ctx.Changes.Select(c => (c.Scope, c.Key, c.Value, c.Line)));
        Assert.All(ctx.Changes, c => Assert.Equal("Create user / test", c.Script));
    }

    [Fact]
    public async Task Pm_Request_MutateBeforeSend()
    {
        var ctx = Context("prerequest");
        ctx.Response = null;
        var (o, _) = await Run("""
            console.log(pm.request.method, pm.request.url.toString(), pm.request.headers.get('accept'), pm.request.body.raw);
            pm.request.headers.add({key: 'X-Sig', value: 's1'});
            pm.request.headers.upsert({key: 'Accept', value: 'text/plain'});
            pm.request.headers.remove('nope');
            pm.request.url.query.add({key: 'q', value: 'a b'});
            pm.request.url.query.remove('page');
            pm.request.body.raw = JSON.stringify({a: 2});
            pm.request.method = 'PUT';
            console.log(pm.request.headers.has('x-sig'), pm.request.url.query.count(), pm.request.url.getHost(), pm.request.url.getPath());
            """, ctx);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("POST {{base}}/users?page=1 application/json {\"a\":1}", o.Console[0].Text);
        Assert.Equal("true 1 {{base}} /users", o.Console[1].Text);
        Assert.Equal("PUT", ctx.Request.Method);
        Assert.Equal([("Accept", "text/plain"), ("X-Sig", "s1")], ctx.Request.Headers.Select(h => (h.Key, h.Value)));
        Assert.Equal([("q", "a b")], ctx.Request.Params.Select(p => (p.Key, p.Value)));
        Assert.Equal("{{base}}/users?q=a%20b", ctx.Request.Url);
        Assert.Equal("{\"a\":2}", ctx.Request.Body.Raw);
    }

    [Fact]
    public async Task Pm_Response_Accessors()
    {
        var (o, _) = await Run("""
            const r = pm.response;
            console.log(r.code, r.status, r.headers.get('content-type'), r.headers.get('X-REQUEST-ID'), r.responseTime, r.responseSize);
            console.log(r.json().name, r.json().tags.length, r.text().length, r.reason());
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("201 Created application/json; charset=utf-8 abc 123 35", o.Console[0].Text);
        Assert.Equal("Ada 1 35 Created", o.Console[1].Text);
    }

    [Fact]
    public async Task Pm_Test_PassFailAndSkip()
    {
        var (o, ctx) = await Run("""
            pm.test('passes', () => {});
            pm.test('fails', () => { throw new Error('nope'); });
            pm.test('async passes', async () => { await new Promise(r => setTimeout(r, 10)); });
            pm.test('async fails', () => new Promise((_, rej) => setTimeout(() => rej(new Error('late')), 10)));
            pm.test('done callback', (done) => { setTimeout(done, 5); });
            pm.test.skip('skipped', () => { throw new Error('not run'); });
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal([("passes", true, (string?)null, false), ("fails", false, "Error: nope", false), ("skipped", false, null, true),
                ("async passes", true, null, false), ("async fails", false, "Error: late", false), ("done callback", true, null, false)],
            ctx.Tests.OrderBy(t => t.Name == "passes" ? 0 : t.Name == "fails" ? 1 : t.Name == "skipped" ? 2 : t.Name == "async passes" ? 3 : t.Name == "async fails" ? 4 : 5)
                .Select(t => (t.Name, t.Passed, t.Error, t.Skipped)));
        Assert.All(ctx.Tests, t => Assert.Equal("Create user / test", t.Source));
    }

    [Fact]
    public async Task Pm_Expect_ChaiChains()
    {
        var (o, ctx) = await Run("""
            pm.test('eql', () => pm.expect({a: [1]}).to.eql({a: [1]}));
            pm.test('status', () => pm.response.to.have.status(201));
            pm.test('status text', () => pm.response.to.have.status('Created'));
            pm.test('header', () => pm.response.to.have.header('X-Request-Id', 'abc'));
            pm.test('ok', () => pm.response.to.be.success);
            pm.test('json body', () => pm.response.to.have.jsonBody('name', 'Ada'));
            pm.test('json', () => pm.response.to.be.json);
            pm.test('time', () => pm.expect(pm.response.responseTime).to.be.below(500));
            pm.test('wrong status', () => pm.response.to.have.status(200));
            pm.test('not', () => pm.response.to.not.have.status(404));
            pm.test('include', () => pm.expect(pm.response.text()).to.include('Ada'));
            """);
        Assert.True(o.Ok, o.Error);
        var failed = ctx.Tests.Where(t => !t.Passed).ToList();
        Assert.Equal("wrong status", Assert.Single(failed).Name);
        Assert.Contains("expected response to have status code 200 but got 201", failed[0].Error);
        Assert.Equal(11, ctx.Tests.Count);
    }

    [Fact]
    public async Task Pm_Legacy_PostmanAndTests()
    {
        var (o, ctx) = await Run("""
            postman.setEnvironmentVariable('legacy', 'yes');
            postman.setGlobalVariable('lg', '1');
            console.log(postman.getEnvironmentVariable('base'), postman.getGlobalVariable('g'), responseCode.code, responseTime);
            console.log(JSON.parse(responseBody).id, responseHeaders['Content-Type'], environment.base, globals.g, data.row, iteration);
            tests['legacy pass'] = responseCode.code === 201;
            tests['legacy fail'] = false;
            postman.clearEnvironmentVariable('legacy');
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("https://api.example.com global 201 123", o.Console[0].Text);
        Assert.Equal("42 application/json; charset=utf-8 https://api.example.com global 7 2", o.Console[1].Text);
        Assert.Equal([("legacy pass", true), ("legacy fail", false)], ctx.Tests.Select(t => (t.Name, t.Passed)));
        Assert.False(ctx.Scopes.Environment.ContainsKey("legacy"));
        Assert.Equal("1", ctx.Scopes.Global["lg"]);
    }

    [Fact]
    public async Task Pm_Info_And_Execution()
    {
        var ctx = Context("prerequest");
        var (o, _) = await Run("""
            console.log(pm.info.eventName, pm.info.iteration, pm.info.iterationCount, pm.info.requestName, pm.info.requestId);
            pm.execution.setNextRequest('Login');
            pm.execution.skipRequest();
            postman.setNextRequest(null);
            """, ctx);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("prerequest 2 5 Create user users/create-user", o.Console[0].Text);
        Assert.True(ctx.SkipRequest);
        Assert.True(ctx.NextRequestSet);
        Assert.Null(ctx.NextRequest);
    }

    [Fact]
    public async Task Pm_TestScriptCannotChangeRequestOrSkip()
    {
        var (o, ctx) = await Run("pm.request.headers.add({key: 'X', value: '1'}); pm.execution.skipRequest();");
        Assert.False(ctx.SkipRequest);
        Assert.DoesNotContain(ctx.Request.Headers, h => h.Key == "X");
        Assert.Contains(o.Console, c => c.Level == "warn" && c.Text.Contains("skipRequest"));
    }
}
