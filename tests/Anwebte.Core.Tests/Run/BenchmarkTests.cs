using System.Diagnostics;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Variables;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Core.Tests.Run;

public sealed class BenchmarkTests : IAsyncLifetime, IDisposable
{
    readonly TempDir _dir = new();
    WebApplication _app = null!;
    string _url = "";
    int _active, _max, _total;

    public async Task InitializeAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.Map("/work", async (HttpContext c) =>
        {
            var now = Interlocked.Increment(ref _active);
            int seen;
            while ((seen = _max) < now && Interlocked.CompareExchange(ref _max, now, seen) != seen) { }
            Interlocked.Increment(ref _total);
            await Task.Delay(40);
            Interlocked.Decrement(ref _active);
            return c.Request.Query["fail"] == "1" ? Results.StatusCode(500) : Results.Text("ok");
        });
        await _app.StartAsync();
        _url = _app.Urls.First();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();
    public void Dispose() => _dir.Dispose();

    Benchmark Bench() => new(new HttpEngine(new CookieJar(), _dir.File("tmp")), SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path);

    [Fact]
    public async Task Benchmark_CountsAndConcurrency()
    {
        var progress = new List<int>();
        var r = await Bench().RunAsync(new RequestSpec { Url = _url + "/work" }, new AuthSpec { Type = "none" }, "", new VariableScopes(),
            new BenchmarkOptions(20, 4), new Progress<int>(n => { lock (progress) progress.Add(n); }), CancellationToken.None);
        Assert.Equal(20, _total);
        Assert.Equal(4, _max);
        Assert.Equal(20, r.Latencies.Count);
        Assert.Equal(0, r.Errors);
        Assert.Equal(20, r.StatusCounts[200]);
        Assert.True(r.Min >= 30 && r.P50 >= r.Min && r.P99 <= r.Max);
        Assert.True(r.RequestsPerSecond > 0);
        Assert.Equal(r.Latencies.Count, r.Histogram.Sum(h => h.Count));
    }

    [Fact]
    public void Benchmark_Percentiles()
    {
        var lat = Enumerable.Range(1, 100).Select(i => (double)i).Reverse().ToList();
        var r = BenchmarkResult.From(lat, 0, new Dictionary<int, int> { [200] = 100 }, TimeSpan.FromSeconds(2));
        Assert.Equal((1, 100, 50, 90, 95, 99), (r.Min, r.Max, r.P50, r.P90, r.P95, r.P99));
        Assert.Equal(50.5, r.Mean);
        Assert.Equal(50, r.RequestsPerSecond);
        Assert.Equal(20, r.Histogram.Count);
        Assert.All(r.Histogram, h => Assert.Equal(5, h.Count));
        var single = BenchmarkResult.From([7], 0, new Dictionary<int, int>(), TimeSpan.FromMilliseconds(10));
        Assert.Equal((7, 7, 7), (single.P50, single.P99, single.Max));
        Assert.Single(single.Histogram);
    }

    [Fact]
    public async Task Benchmark_ErrorsAndStatuses()
    {
        var r = await Bench().RunAsync(new RequestSpec { Url = _url + "/work?fail=1" }, new AuthSpec { Type = "none" }, "", new VariableScopes(),
            new BenchmarkOptions(6, 3), null, CancellationToken.None);
        Assert.Equal(6, r.StatusCounts[500]);
        var refused = await Bench().RunAsync(new RequestSpec { Url = "http://127.0.0.1:1/" }, new AuthSpec { Type = "none" }, "", new VariableScopes(),
            new BenchmarkOptions(3, 3), null, CancellationToken.None);
        Assert.Equal(3, refused.Errors);
        Assert.NotNull(refused.FirstError);
    }

    sealed class Sync(Action<int> report) : IProgress<int> { public void Report(int value) => report(value); }

    [Fact]
    public async Task Benchmark_Cancel()
    {
        // Cancel once a few sends are done (a timer would race a loaded machine).
        using var cts = new CancellationTokenSource();
        var sw = new Stopwatch();
        var r = await Bench().RunAsync(new RequestSpec { Url = _url + "/work" }, new AuthSpec { Type = "none" }, "", new VariableScopes(),
            new BenchmarkOptions(10_000, 2), new Sync(n => { if (n == 3) { sw.Start(); cts.Cancel(); } }), cts.Token);
        Assert.True(r.Cancelled);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"stopping took {sw.Elapsed}");
        Assert.InRange(r.Latencies.Count, 1, 100);
    }
}
