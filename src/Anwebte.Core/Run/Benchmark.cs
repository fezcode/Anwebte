using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Run;

public sealed record BenchmarkOptions(int Count, int Concurrency);

public sealed record HistogramBucket(double From, double To, int Count);

/// <summary>Latencies in milliseconds and what they add up to. Percentiles are nearest-rank.</summary>
public sealed record BenchmarkResult(
    IReadOnlyList<double> Latencies, int Errors, string? FirstError, IReadOnlyDictionary<int, int> StatusCounts, TimeSpan Duration, bool Cancelled,
    double Min, double Mean, double P50, double P90, double P95, double P99, double Max, double RequestsPerSecond, IReadOnlyList<HistogramBucket> Histogram)
{
    public static BenchmarkResult From(IReadOnlyList<double> latencies, int errors, IReadOnlyDictionary<int, int> statuses, TimeSpan duration,
        bool cancelled = false, string? firstError = null)
    {
        var sorted = latencies.OrderBy(x => x).ToList();
        double P(double p) => sorted.Count == 0 ? 0 : sorted[Math.Max(0, (int)Math.Ceiling(p / 100 * sorted.Count) - 1)];
        var buckets = new List<HistogramBucket>();
        if (sorted.Count > 0)
        {
            var min = sorted[0];
            var max = sorted[^1];
            var n = max == min ? 1 : Math.Min(20, sorted.Count);
            var width = n == 1 ? 0 : (max - min) / n;
            var counts = new int[n];
            foreach (var v in sorted) counts[n == 1 ? 0 : Math.Min((int)((v - min) / width), n - 1)]++;
            for (var i = 0; i < n; i++) buckets.Add(new HistogramBucket(min + i * width, n == 1 ? max : min + (i + 1) * width, counts[i]));
        }
        var total = sorted.Count + errors;
        return new BenchmarkResult(latencies, errors, firstError, statuses, duration, cancelled,
            sorted.Count == 0 ? 0 : sorted[0], sorted.Count == 0 ? 0 : sorted.Average(), P(50), P(90), P(95), P(99), sorted.Count == 0 ? 0 : sorted[^1],
            duration.TotalSeconds > 0 ? total / duration.TotalSeconds : 0, buckets);
    }
}

/// <summary>
/// Sends one request N times with C at once and measures it. Scripts do not run (they would measure the script engine,
/// not the server); variables, auth, cookies and the network settings apply as for a normal send.
/// </summary>
public sealed class Benchmark(HttpEngine engine, SecretVault vault, string workspaceRoot)
{
    public const int MaxConcurrency = 256;
    public const int MaxCount = 1_000_000;
    /// <summary>Within the limits: at most a million sends, 256 at once (more would exhaust the machine's ports).</summary>
    public static BenchmarkOptions Clamp(BenchmarkOptions o) =>
        new(Math.Clamp(o.Count, 1, MaxCount), Math.Clamp(o.Concurrency, 1, Math.Min(MaxConcurrency, Math.Clamp(o.Count, 1, MaxCount))));

    public async Task<BenchmarkResult> RunAsync(RequestSpec spec, AuthSpec auth, string authOwner, VariableScopes scopes, BenchmarkOptions options,
        IProgress<int>? progress, CancellationToken ct)
    {
        var limited = Clamp(options);
        var count = limited.Count;
        var concurrency = limited.Concurrency;
        var latencies = new List<double>();
        var statuses = new Dictionary<int, int>();
        var errors = 0;
        string? firstError = null;
        var next = 0;
        var done = 0;
        var gate = new object();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        async Task Worker()
        {
            while (!ct.IsCancellationRequested && Interlocked.Increment(ref next) <= count)
            {
                PreparedRequest? prepared = null;
                ResponseResult r;
                try
                {
                    prepared = RequestPreparer.Prepare(new RequestContext(spec, auth, authOwner, scopes, vault, workspaceRoot));
                    r = await engine.SendAsync(prepared, spec.Settings, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e)
                {
                    r = new ResponseResult { ErrorKind = ErrorKind.Other, ErrorMessage = e.Message };
                }
                finally { prepared?.Message.Dispose(); }
                r.Body?.Dispose();
                if (r.ErrorKind == ErrorKind.Cancelled && ct.IsCancellationRequested) return;
                lock (gate)
                {
                    if (r.IsError) { errors++; firstError ??= r.ErrorMessage; }
                    else
                    {
                        latencies.Add(r.Timings.Total.TotalMilliseconds);
                        var s = r.Status ?? 0;
                        statuses[s] = statuses.GetValueOrDefault(s) + 1;
                    }
                }
                progress?.Report(Interlocked.Increment(ref done));
            }
        }

        await Task.WhenAll(Enumerable.Range(0, concurrency).Select(_ => Task.Run(Worker))).ConfigureAwait(false);
        sw.Stop();
        lock (gate) return BenchmarkResult.From(latencies.ToList(), errors, new Dictionary<int, int>(statuses), sw.Elapsed, ct.IsCancellationRequested, firstError);
    }
}
