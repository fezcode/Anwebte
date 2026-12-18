using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Run;

public class ReviewFix05Tests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    const string Secret = "a+b=/\"\\'&ä secret";

    [Fact]
    public void SecretMask_CoversEncodedForms()
    {
        var mask = new SecretMask();
        mask.Add(Secret);
        mask.Add("ab");   // too short to mask without destroying ordinary text
        var forms = new[]
        {
            Secret,
            Uri.EscapeDataString(Secret),
            RequestPreparer.Escape(Secret),
            JsonSerializer.Serialize(Secret)[1..^1],
            new XText(Secret).ToString(),
            System.Net.WebUtility.HtmlEncode(Secret),
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:" + Secret)),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Secret)),
        };
        foreach (var f in forms)
        {
            var masked = mask.Mask("before " + f + " after");
            Assert.DoesNotContain(f.Replace("Basic ", ""), masked);
            Assert.Contains("••••", masked);
            Assert.StartsWith("before ", masked);
        }
        Assert.Equal("abc", mask.Mask("abc"));
    }

    [Fact]
    public void SecretMask_MasksRunResultsAndEveryReport()
    {
        var mask = new SecretMask();
        mask.Add(Secret);
        var url = "https://x.example/u?key=" + RequestPreparer.Escape(Secret);
        var run = new RunResult
        {
            Name = "R", Started = DateTimeOffset.Now, Finished = DateTimeOffset.Now, Iterations = 1,
            Steps = [new RunStep(0, "r", "R", "GET", url, 200, "OK", 1, 1,
                [new TestResult("t", false, "expected '" + Secret + "' to equal 'x'", "s")],
                [new ConsoleEntry(DateTimeOffset.Now, "log", "token " + Secret, "s")], null, false)],
        };
        var masked = mask.Mask(run);
        foreach (var text in new[] { JsonReport.Write(masked), JUnitReport.Write(masked), HtmlReport.Write(masked) })
            foreach (var f in new[] { Secret, Uri.EscapeDataString(Secret), RequestPreparer.Escape(Secret), JsonSerializer.Serialize(Secret)[1..^1], new XText(Secret).ToString() })
                Assert.DoesNotContain(f, text);
    }

    [Fact]
    public void SecretMask_FromVault_TakesEveryStoredSecret()
    {
        var vault = SecretVault.Load(_dir.File("v.bin"), new FakeProtector());
        vault.Set("auth/c/r/password", "hunter22");
        vault.Set("env/dev/token", "tok-123456");
        var mask = SecretMask.FromVault(vault);
        Assert.Equal("•••• ••••", mask.Mask("hunter22 tok-123456"));
    }

    [Fact]
    public void JUnit_LoneSurrogates_AreReplaced()
    {
        var run = new RunResult
        {
            Name = "R", Started = DateTimeOffset.Now, Finished = DateTimeOffset.Now, Iterations = 1,
            Steps = [new RunStep(0, "r", "R\uDC00", "GET", "u", 200, "OK", 1, 1, [new TestResult("\uD800 ok \uD83D\uDE00", false, "e\uDFFF", "s")], [], null, false)],
        };
        var xml = JUnitReport.Write(run);
        Assert.Contains("\uD83D\uDE00", XDocument.Parse(xml).ToString());
    }

    [Fact]
    public async Task Runner_PersistsChangesInRecordedOrder()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws"), "W");
        var vault = SecretVault.Load(_dir.File("v2.bin"), new FakeProtector());
        var store = new WorkspaceStore(ws, vault);
        var c = store.CreateCollection("C");
        var a = store.CreateRequest(c, "A", new RequestSpec { Url = "http://127.0.0.1:1/a", Scripts = new ScriptSet { Pre = "p", Test = "t" } });
        var b = store.CreateRequest(c, "B", new RequestSpec { Url = "http://127.0.0.1:1/b", Scripts = new ScriptSet { Pre = "p", Test = "t" } });
        var env = store.CreateEnvironment("Dev");
        store.SaveEnvironment(env);
        var state = new LocalState();
        // Iteration 1: A sets 1, B sets 2. Iteration 2: A sets 3, B sets nothing. The run ends with 3.
        var engine = new ScriptedChanges(new()
        {
            [("A", 0)] = "1", [("B", 0)] = "2", [("A", 1)] = "3",
        });
        var runner = new CollectionRunner(new SendPipeline(engine, new HttpEngine(new CookieJar(), _dir.File("tmp")), vault, new CookieJar(), ws.Root), ws, state, vault);
        await runner.RunAsync(new RunOptions([a.RelativePath, b.RelativePath], Iterations: 2, Environment: env), null, CancellationToken.None);
        Assert.Equal("3", state.Current[VariableScopes.EnvStateId(env.Slug)]["x"]);
    }

    [Fact]
    public async Task Runner_ReadsSnapshotState_PersistsToTarget()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws3"), "W");
        var vault = SecretVault.Load(_dir.File("v3.bin"), new FakeProtector());
        var store = new WorkspaceStore(ws, vault);
        var a = store.CreateRequest(store.CreateCollection("C"), "A", new RequestSpec { Url = "http://127.0.0.1:1/a", Scripts = new ScriptSet { Pre = "p", Test = "t" } });
        var env = store.CreateEnvironment("Dev");
        store.SaveEnvironment(env);
        var live = new LocalState();
        live.Current[VariableScopes.EnvStateId(env.Slug)] = new() { ["seen"] = "live" };
        var snapshot = live.Clone();
        live.Current[VariableScopes.EnvStateId(env.Slug)]["seen"] = "changed after the run started";
        var engine = new ScriptedChanges(new() { [("A", 0)] = "1" });
        var runner = new CollectionRunner(new SendPipeline(engine, new HttpEngine(new CookieJar(), _dir.File("tmp")), vault, new CookieJar(), ws.Root), ws, snapshot, vault, persistTo: live);
        await runner.RunAsync(new RunOptions([a.RelativePath], Environment: env), null, CancellationToken.None);
        Assert.Equal("live", engine.Seen);
        Assert.Equal("1", live.Current[VariableScopes.EnvStateId(env.Slug)]["x"]);
        Assert.False(snapshot.Current[VariableScopes.EnvStateId(env.Slug)].ContainsKey("x"));
    }

    [Fact]
    public void Benchmark_Limits()
    {
        Assert.Equal(Benchmark.MaxConcurrency, Benchmark.Clamp(new BenchmarkOptions(100_000, 100_000)).Concurrency);
        Assert.Equal(Benchmark.MaxCount, Benchmark.Clamp(new BenchmarkOptions(2_000_000_000, 1)).Count);
    }

    /// <summary>A fake script engine: in test scripts, sets environment x to the value for (request, iteration).</summary>
    sealed class ScriptedChanges(Dictionary<(string, int), string> values) : IScriptEngine
    {
        public string? Seen;
        public Task<ScriptOutcome> RunAsync(ScriptRun run, ScriptContext context, CancellationToken ct)
        {
            Seen ??= context.Scopes.Environment.GetValueOrDefault("seen");
            if (context.EventName == "test" && values.TryGetValue((context.RequestName, context.Iteration), out var v))
            {
                context.Scopes.Environment["x"] = v;
                context.Changes.Add(new VariableChange(VariableScope.Environment, "x", v, run.Name, 1));
            }
            return Task.FromResult(new ScriptOutcome(true, null, null, []));
        }
    }
}
