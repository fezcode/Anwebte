using System.Diagnostics;
using Anwebte.Core.Scripting;

namespace Anwebte.Scripting.Tests;

public class EngineTests
{
    static readonly ScriptLimits Fast = ScriptLimits.Default with { Timeout = TimeSpan.FromSeconds(1) };

    static Task<ScriptOutcome> Run(string source, ScriptLimits? limits = null) =>
        new JintScriptEngine(limits ?? ScriptLimits.Default).RunAsync(new ScriptRun("test script", source), new ScriptContext(), CancellationToken.None);

    [Fact]
    public async Task Script_Console_CollectsLevels()
    {
        var o = await Run("console.log('a', 1, {x: [1, 2]}); console.info('i'); console.warn('w'); console.error(new Error('boom')); console.debug(null, undefined);");
        Assert.True(o.Ok, o.Error);
        Assert.Equal([("log", "a 1 {\"x\":[1,2]}"), ("info", "i"), ("warn", "w"), ("error", "Error: boom"), ("log", "null undefined")],
            o.Console.Select(c => (c.Level, c.Text)));
        Assert.All(o.Console, c => Assert.Equal("test script", c.Source));
    }

    [Fact]
    public async Task Script_AsyncAwaitTimers()
    {
        var o = await Run("""
            (async () => {
              await new Promise(r => setTimeout(r, 50));
              console.log('after timeout');
              let n = 0;
              const id = setInterval(() => { n++; console.log('tick ' + n); if (n === 3) clearInterval(id); }, 200);
              const cancelled = setTimeout(() => console.log('never'), 20);
              clearTimeout(cancelled);
              setTimeout((a, b) => console.log('args ' + a + b), 5, 'x', 'y');
            })();
            Promise.resolve().then(() => console.log('microtask'));
            console.log('sync');
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal(["sync", "microtask", "after timeout", "args xy", "tick 1", "tick 2", "tick 3"], o.Console.Select(c => c.Text));
    }

    [Theory]
    [InlineData("while (true) {}")]
    [InlineData("new Promise(() => {}); setInterval(() => {}, 5);")]
    [InlineData("(async () => { await new Promise(r => setTimeout(r, 60000)); })();")]
    [InlineData("function f() { return f(); } f();")]
    public async Task Script_TimeLimit_StopsLoopsAndTimers(string source)
    {
        var sw = Stopwatch.StartNew();
        var o = await Run(source, Fast);
        Assert.False(o.Ok);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2.5), $"took {sw.Elapsed}");
        Assert.Matches("ran longer than|too deep|too much memory", o.Error);
        Assert.Contains(o.Console, c => c.Level == "error" && c.Text == o.Error);
    }

    [Fact]
    public async Task Script_TimeLimit_UnresolvedPromiseAloneEndsAtOnce()
    {
        // A promise nobody resolves, with no timer or request pending, cannot make progress: the script is done
        // at once, not when the 1 s limit runs out. (Warm up first: the first run in a process parses the bundles.)
        await Run("1;", Fast);
        var sw = Stopwatch.StartNew();
        var o = await Run("new Promise(() => {}).then(() => console.log('never')); console.log('done');", Fast);
        Assert.True(o.Ok, o.Error);
        Assert.True(sw.ElapsedMilliseconds < 700, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Script_Sandbox_NoClrNoFs()
    {
        var o = await Run("""
            console.log(typeof System, typeof importNamespace, typeof clrType, typeof process, typeof Deno);
            try { require('fs'); } catch (e) { console.log(e.message); }
            try { require('child_process'); } catch (e) { console.log(e.message); }
            """);
        Assert.True(o.Ok, o.Error);
        Assert.Equal("undefined undefined undefined undefined undefined", o.Console[0].Text);
        Assert.Equal("fs is not available in ANWEBTE scripts", o.Console[1].Text);
        Assert.Equal("child_process is not available in ANWEBTE scripts", o.Console[2].Text);
    }

    [Fact]
    public async Task Script_SyntaxError_ReportsLine()
    {
        var o = await Run("let a = 1;\nlet b = ;\n");
        Assert.False(o.Ok);
        Assert.Equal(2, o.ErrorLine);
        Assert.Contains("test script", o.Error);
    }

    [Fact]
    public async Task Script_RuntimeError_ReportsLineAndKeepsEarlierConsole()
    {
        var o = await Run("console.log('before');\nnull.x;\n");
        Assert.False(o.Ok);
        Assert.Equal(2, o.ErrorLine);
        Assert.Equal("before", o.Console[0].Text);
        Assert.Contains("TypeError", o.Error);
    }

    [Fact]
    public async Task Script_TopLevelAwait_ErrorsKeepTheirLine()
    {
        var o = await Run("console.log('a');\nawait Promise.resolve();\nnull.x;\n");
        Assert.False(o.Ok);
        Assert.Equal(3, o.ErrorLine);
        Assert.Contains("TypeError", o.Error);
        var ok = await Run("const v = await new Promise(r => setTimeout(() => r(7), 5));\nconsole.log(v);\nif (v) return;\nconsole.log('not reached');");
        Assert.True(ok.Ok, ok.Error);
        Assert.Equal(["7"], ok.Console.Select(c => c.Text));
    }

    [Fact]
    public async Task Script_ErrorInTimerCallback_IsReported()
    {
        var o = await Run("setTimeout(() => { throw new Error('late'); }, 5);");
        Assert.False(o.Ok);
        Assert.Contains("late", o.Error);
    }

    [Fact]
    public async Task Script_Cancellation_Stops()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var sw = Stopwatch.StartNew();
        var o = await new JintScriptEngine(ScriptLimits.Default).RunAsync(new ScriptRun("s", "setInterval(() => {}, 5);"), new ScriptContext(), cts.Token);
        Assert.False(o.Ok);
        Assert.Contains("cancelled", o.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
    }
}
