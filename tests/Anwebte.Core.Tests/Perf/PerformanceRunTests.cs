using System.Diagnostics;
using System.Text.Json;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Tests.Http;
using Anwebte.Core.Scripting;

namespace Anwebte.Core.Tests.Perf;

public class PerformanceRunTests : IClassFixture<TestServer>, IDisposable
{
    readonly TestServer _server;
    readonly TempDir _dir = new();
    public PerformanceRunTests(TestServer server) => _server = server;
    public void Dispose() => _dir.Dispose();

    (PerformanceRun Run, WorkspaceStore Store, CollectionItem C) Setup()
    {
        var ws = WorkspaceStore.Create(_dir.File("ws" + Guid.NewGuid().ToString("N")[..6]), "W");
        var vault = SecretVault.Load(_dir.File("v" + Guid.NewGuid().ToString("N")[..6] + ".bin"), new FakeProtector());
        var store = new WorkspaceStore(ws, vault);
        var jar = new CookieJar();
        var engine = new HttpEngine(jar, _dir.File("tmp"));
        var pipeline = new SendPipeline(new NoScripts(), engine, vault, jar, ws.Root);
        return (new PerformanceRun(pipeline, ws, new LocalState(), vault), store, store.CreateCollection("Load"));
    }

    [Fact]
    public async Task Perf_Counts_Exact()
    {
        var (run, store, c) = Setup();
        var ok = store.CreateRequest(c, "ok", new RequestSpec { Url = _server.Url + "/echo" });
        var bad = store.CreateRequest(c, "bad", new RequestSpec { Url = _server.Url + "/status/500" });
        var seconds = new List<PerfSecond>();
        var result = await run.RunAsync(new PerfOptions([ok.RelativePath, bad.RelativePath], Users: 4, Duration: TimeSpan.FromSeconds(2)),
            new SyncProgress<PerfSecond>(seconds.Add), CancellationToken.None);
        Assert.True(result.Requests > 10, $"{result.Requests} requests");
        Assert.Equal(result.Requests, result.PerRequest.Sum(r => r.Requests));
        Assert.Equal(result.Requests, result.Seconds.Sum(s => s.Requests));
        Assert.Equal(result.PerRequest.Single(r => r.Name == "bad").Requests, result.Errors);
        Assert.Equal(0, result.PerRequest.Single(r => r.Name == "ok").Errors);
        Assert.Equal(result.Errors, result.Seconds.Sum(s => s.Errors));
        Assert.True(seconds.Count >= 2);
        Assert.True(result.P50 > 0 && result.P50 <= result.P90 && result.P90 <= result.P99);
        Assert.False(result.Cancelled);
    }

    [Fact]
    public async Task Perf_Profiles()
    {
        var ramp = new PerfOptions([], Users: 10, Duration: TimeSpan.FromSeconds(20), Shape: LoadShape.RampUp, RampUp: TimeSpan.FromSeconds(10));
        Assert.Equal([1, 1, 5, 10, 10], new[] { 0.0, 0.5, 5, 10, 15 }.Select(t => PerformanceRun.UsersAt(ramp, t)));
        var spike = new PerfOptions([], Users: 5, Duration: TimeSpan.FromSeconds(20), Shape: LoadShape.Spike, SpikeAt: TimeSpan.FromSeconds(3), SpikeUsers: 20, SpikeFor: TimeSpan.FromSeconds(2));
        Assert.Equal([5, 25, 25, 5], new[] { 2.0, 3, 4.9, 5.5 }.Select(t => PerformanceRun.UsersAt(spike, t)));
        var fixedLoad = new PerfOptions([], Users: 7, Duration: TimeSpan.FromSeconds(5));
        Assert.All(new[] { 0.0, 2, 4.9 }, t => Assert.Equal(7, PerformanceRun.UsersAt(fixedLoad, t)));

        var (run, store, c) = Setup();
        var r = store.CreateRequest(c, "slowish", new RequestSpec { Url = _server.Url + "/slow/50" });
        var result = await run.RunAsync(new PerfOptions([r.RelativePath], Users: 6, Duration: TimeSpan.FromSeconds(4), Shape: LoadShape.RampUp, RampUp: TimeSpan.FromSeconds(3)), null, CancellationToken.None);
        Assert.True(result.Seconds[0].ActiveUsers < result.Seconds[^1].ActiveUsers, string.Join(",", result.Seconds.Select(s => s.ActiveUsers)));
        Assert.Equal(6, result.Seconds.Max(s => s.ActiveUsers));
    }

    [Fact]
    public async Task Perf_Cancel_Prompt()
    {
        var (run, store, c) = Setup();
        var r = store.CreateRequest(c, "very slow", new RequestSpec { Url = _server.Url + "/slow/5000" });
        using var cts = new CancellationTokenSource(500);
        var sw = Stopwatch.StartNew();
        var result = await run.RunAsync(new PerfOptions([r.RelativePath], Users: 20, Duration: TimeSpan.FromSeconds(60)), null, cts.Token);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
        Assert.True(result.Cancelled);
    }

    [Fact]
    public void Perf_Buckets_Bounded()
    {
        var h = new LatencyHistogram();
        var size = h.BucketCount;
        var rng = new Random(7);
        var exact = new List<double>();
        for (var i = 0; i < 1_000_000; i++)
        {
            var v = Math.Exp(rng.NextDouble() * 8);   // 1 ms .. ~3 s
            h.Add(v);
            if (i % 10 == 0) exact.Add(v);
        }
        Assert.Equal(size, h.BucketCount);
        Assert.Equal(1_000_000, h.Count);
        exact.Sort();
        foreach (var p in new[] { 0.5, 0.9, 0.99 })
        {
            var want = exact[(int)(p * (exact.Count - 1))];
            Assert.InRange(h.Percentile(p), want * 0.96, want * 1.04);
        }
        Assert.Equal(0, new LatencyHistogram().Percentile(0.5));
        // A percentile never exceeds the largest value seen (bucket midpoints are clamped).
        var one = new LatencyHistogram();
        one.Add(212);
        Assert.True(one.Percentile(0.99) <= 212, one.Percentile(0.99).ToString());
        // Options are clamped to the documented limits.
        var clamped = PerformanceRun.Clamp(new PerfOptions([], Users: 50_000, Duration: TimeSpan.FromDays(3)));
        Assert.Equal((1000, TimeSpan.FromHours(24)), (clamped.Users, clamped.Duration));
    }

    [Fact]
    public async Task Perf_Report_Html()
    {
        var (run, store, c) = Setup();
        var r = store.CreateRequest(c, "<b>echo</b>", new RequestSpec { Url = _server.Url + "/echo" });
        var result = await run.RunAsync(new PerfOptions([r.RelativePath], Users: 2, Duration: TimeSpan.FromSeconds(1)), null, CancellationToken.None);
        var html = PerfReport.Html(result, "Load");
        Assert.Contains("<svg", html);
        Assert.Contains("&lt;b&gt;echo&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>echo</b>", html);
        Assert.Contains(result.Requests.ToString(), html);
        var json = JsonDocument.Parse(PerfReport.Json(result)).RootElement;
        Assert.Equal(result.Requests, json.GetProperty("requests").GetInt32());
    }

    sealed class NoScripts : IScriptEngine
    {
        public Task<ScriptOutcome> RunAsync(ScriptRun run, ScriptContext context, CancellationToken ct) => Task.FromResult(new ScriptOutcome(true, null, null, []));
    }

    sealed class SyncProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) { lock (this) report(value); } }
}
