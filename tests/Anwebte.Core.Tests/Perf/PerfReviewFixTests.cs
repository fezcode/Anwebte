using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Tests.Http;

namespace Anwebte.Core.Tests.Perf;

public class PerfReviewFixTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();
    public PerfReviewFixTests(TestServer server) => _server = server;
    public void Dispose() => _dir.Dispose();

    sealed class Scripts(bool boom) : IScriptEngine
    {
        public Task<ScriptOutcome> RunAsync(ScriptRun run, ScriptContext context, CancellationToken ct) =>
            boom ? throw new InvalidOperationException("collection was modified") : Task.FromResult(new ScriptOutcome(true, null, null, []));
    }

    (PerformanceRun Run, WorkspaceStore Store, CollectionItem C) Setup(bool boom = false)
    {
        var ws = WorkspaceStore.Create(_dir.File("ws" + Guid.NewGuid().ToString("N")[..6]), "W");
        var vault = SecretVault.Load(_dir.File("v" + Guid.NewGuid().ToString("N")[..6] + ".bin"), new FakeProtector());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var pipeline = new SendPipeline(new Scripts(boom), new HttpEngine(jar, _dir.File("tmp")), vault, jar, ws.Root);
        return (new PerformanceRun(pipeline, ws, new LocalState(), vault), store, store.CreateCollection("Load"));
    }

    sealed class Collect : IProgress<PerfSecond>
    {
        public readonly List<PerfSecond> Seconds = new();
        public void Report(PerfSecond value) { lock (Seconds) Seconds.Add(value); }
    }

    [Fact]
    public async Task Fix_C1_C2_I1_LiveSeconds_Stops_AndBoundedBuckets()
    {
        var (run, store, c) = Setup();
        var r = store.CreateRequest(c, "slow", new RequestSpec { Url = _server.Url + "/slow/1200" });
        var live = new Collect();
        var result = await run.RunAsync(new PerfOptions([r.RelativePath], Users: 5, Duration: TimeSpan.FromSeconds(4)), live, CancellationToken.None);
        // Requests cut off when the time is up are neither errors nor counted.
        Assert.Equal(0, result.Errors);
        Assert.True(result.Requests >= 10, $"{result.Requests}");
        // Every request shows in a live second (filed by when it completed), exactly once.
        Assert.Equal(result.Requests, live.Seconds.Sum(s => s.Requests));
        Assert.Equal(result.Requests, result.Seconds.Sum(s => s.Requests));
        // Only the current and previous second keep a latency histogram.
        Assert.True(run.MaxOpenSeconds <= 3, $"{run.MaxOpenSeconds} open seconds");

        using var cts = new CancellationTokenSource(800);
        var cancelled = await run.RunAsync(new PerfOptions([r.RelativePath], Users: 5, Duration: TimeSpan.FromSeconds(30)), null, cts.Token);
        Assert.True(cancelled.Cancelled);
        Assert.Equal(0, cancelled.Errors);
    }

    [Fact]
    public async Task Fix_I2_UserFault_IsAnError_NotACrash()
    {
        var (run, store, c) = Setup(boom: true);
        var r = store.CreateRequest(c, "boom", new RequestSpec { Url = _server.Url + "/echo" });
        r.Spec.Scripts.Test = "x";
        store.Save(r);
        var result = await run.RunAsync(new PerfOptions([r.RelativePath], Users: 3, Duration: TimeSpan.FromSeconds(1)), null, CancellationToken.None);
        Assert.True(result.Errors > 3, $"{result.Errors} errors");
        Assert.Equal(result.Requests, result.Errors);
    }
}
