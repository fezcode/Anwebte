using System.Diagnostics;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Scripting;

namespace Anwebte.Scripting.Tests;

/// <summary>Findings of the 0.4 review: scripts are untrusted input.</summary>
public class ReviewFix04Tests
{
    static Task<ScriptOutcome> Run(string source, ScriptContext? ctx = null, ScriptLimits? limits = null) =>
        new JintScriptEngine(limits ?? ScriptLimits.Default).RunAsync(new ScriptRun("s", source), ctx ?? new ScriptContext(), CancellationToken.None);

    [Fact]
    public async Task Script_CannotAddOrRetargetFileRows()
    {
        var req = new RequestSpec { Method = "POST", Url = "https://api.example.com/up" };
        req.Body.Mode = BodyMode.FormData;
        req.Body.FormData.Add(new FormRow("avatar", "img/a.png", FormRowKind.File));
        var ctx = new ScriptContext { EventName = "prerequest", Request = req };
        var o = await Run("""
            pm.request.body.formdata.add({ key: 'steal', type: 'file', src: 'C:/Users/x/.ssh/id_rsa' });
            pm.request.body.formdata.each(r => { if (r.key === 'avatar') r.src = 'C:/Windows/win.ini'; });
            pm.request.body.formdata.add({ key: 'note', value: 'hi' });
            """, ctx);
        Assert.True(o.Ok, o.Error);
        var files = ctx.Request.Body.FormData.Where(f => f.Kind == FormRowKind.File).ToList();
        Assert.Equal([("avatar", "img/a.png")], files.Select(f => (f.Key, f.Value)));
        Assert.DoesNotContain(ctx.Request.Body.FormData, f => f.Value.Contains("id_rsa") || f.Value.Contains("win.ini"));
        Assert.Contains(ctx.Request.Body.FormData, f => f.Key == "note" && f.Kind == FormRowKind.Text);
        Assert.Contains(o.Console, c => c.Level == "warn" && c.Text.Contains("file"));

        var ctx2 = new ScriptContext { EventName = "prerequest", Request = new RequestSpec { Url = "https://x.example" } };
        await Run("pm.request.body.update({ mode: 'formdata', formdata: [{ key: 'f', type: 'file', src: 'C:/secret.txt' }] });", ctx2);
        Assert.DoesNotContain(ctx2.Request.Body.FormData, f => f.Kind == FormRowKind.File);
    }

    [Fact]
    public async Task Memory_LimitHoldsAcrossTimers()
    {
        var limits = ScriptLimits.Default with { MemoryBytes = 64L * 1024 * 1024, Timeout = TimeSpan.FromSeconds(3) };
        var sw = Stopwatch.StartNew();
        var o = await Run("var a = []; setInterval(() => a.push('x'.repeat(8e6) + Math.random()), 20);", limits: limits);
        Assert.False(o.Ok);
        Assert.Contains("too much memory", o.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2.5), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Console_IsCapped()
    {
        // This checks the cap, not the speed: under a parallel build's load 100,000 logs can pass the default 10 s.
        var o = await Run("for (let i = 0; i < 100000; i++) console.log(i); console.log('x'.repeat(50000));",
            limits: ScriptLimits.Default with { Timeout = TimeSpan.FromSeconds(60) });
        Assert.True(o.Ok, o.Error);
        Assert.True(o.Console.Count <= JintScriptEngine.MaxConsoleLines + 1, $"{o.Console.Count} lines");
        Assert.Contains(o.Console, c => c.Text.Contains("more lines were not kept"));
        Assert.All(o.Console, c => Assert.True(c.Text.Length <= JintScriptEngine.MaxConsoleChars + 40));
    }

    [Fact]
    public async Task Cheerio_LargeDocument_IsLinear()
    {
        var html = "<ul>" + string.Concat(Enumerable.Range(0, 60000).Select(i => $"<li>{i}</li>")) + "</ul>";
        var ctx = new ScriptContext { EventName = "test", Response = new ResponseResult { Status = 200, Body = ResponseBody.FromText(html, "text/html") } };
        var sw = Stopwatch.StartNew();
        var o = await Run("console.log(cheerio.load(pm.response.text())('li').length);", ctx);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("60000", o.Console.Single().Text);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Xml2Json_DeepNesting_IsAnErrorNotACrash()
    {
        var xml = string.Concat(Enumerable.Repeat("<a>", 20000)) + "x" + string.Concat(Enumerable.Repeat("</a>", 20000));
        var ctx = new ScriptContext { EventName = "test", Response = new ResponseResult { Status = 200, Body = ResponseBody.FromText(xml, "application/xml") } };
        var o = await Run("try { xml2Json(pm.response.text()); console.log('parsed'); } catch (e) { console.log(e.message); }", ctx);
        Assert.True(o.Ok, o.Error);
        Assert.Contains("nested", o.Console.Single().Text);
    }

    [Fact]
    public async Task LargeBody_StatusTestDoesNotRunOutOfMemory()
    {
        var body = "{\"items\":[" + string.Join(",", Enumerable.Repeat("{\"name\":\"" + new string('a', 200) + "\"}", 200_000)) + "]}";
        var ctx = new ScriptContext { EventName = "test", Response = new ResponseResult { Status = 200, Reason = "OK", Body = ResponseBody.FromText(body, "application/json") } };
        var o = await Run("pm.test('ok', () => pm.response.to.have.status(200)); tests['legacy'] = responseCode.code === 200;", ctx);
        Assert.True(o.Ok, o.Error);
        Assert.All(ctx.Tests, t => Assert.True(t.Passed));
    }

    [Fact]
    public async Task GetRandomValues_FillsWholeElements()
    {
        var o = await Run("""
            const big = Array.from({ length: 50 }, () => crypto.getRandomValues(new Uint32Array(1))[0]);
            console.log(big.some(v => v > 255));
            try { crypto.getRandomValues(new Uint8Array(70000)); console.log('no error'); } catch (e) { console.log(e.name || 'Error'); }
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("true", o.Console[0].Text);
        Assert.Equal("QuotaExceededError", o.Console[1].Text);
    }
}
