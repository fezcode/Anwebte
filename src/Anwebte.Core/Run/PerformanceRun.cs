using System.Collections.Concurrent;
using System.Diagnostics;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Run;

/// <summary>
/// Latencies in fixed logarithmic buckets (2% wide, 0.01 ms to about 30 minutes): percentiles within a few percent,
/// in constant memory however long the run.
/// </summary>
public sealed class LatencyHistogram
{
    const double Min = 0.01, Factor = 1.02;
    static readonly int Buckets = (int)Math.Ceiling(Math.Log(30 * 60 * 1000 / Min) / Math.Log(Factor)) + 1;
    readonly long[] _counts = new long[Buckets];

    public long Count { get; private set; }
    public double Max { get; private set; }
    public int BucketCount => _counts.Length;

    public void Add(double ms)
    {
        var i = ms <= Min ? 0 : Math.Min(Buckets - 1, (int)(Math.Log(ms / Min) / Math.Log(Factor)) + 1);
        _counts[i]++;
        Count++;
        if (ms > Max) Max = ms;
    }

    public void Add(LatencyHistogram other)
    {
        for (var i = 0; i < _counts.Length; i++) _counts[i] += other._counts[i];
        Count += other.Count;
        Max = Math.Max(Max, other.Max);
    }

    /// <summary>The value at <paramref name="p"/> (0..1): the bucket's midpoint.</summary>
    public double Percentile(double p)
    {
        if (Count == 0) return 0;
        var rank = (long)Math.Ceiling(p * Count);
        long seen = 0;
        for (var i = 0; i < _counts.Length; i++)
        {
            seen += _counts[i];
            if (seen >= Math.Max(1, rank)) return Math.Min(Max, i == 0 ? Min : Min * Math.Pow(Factor, i - 0.5));
        }
        return Max;
    }
}

public enum LoadShape { Fixed, RampUp, Spike }

/// <summary>What a performance run does: requests in order per virtual user, how many users over time, for how long.</summary>
public sealed record PerfOptions(IReadOnlyList<string> Paths, int Users, TimeSpan Duration, LoadShape Shape = LoadShape.Fixed,
    TimeSpan RampUp = default, TimeSpan SpikeAt = default, int SpikeUsers = 0, TimeSpan SpikeFor = default, int ThinkMs = 0, EnvironmentDef? Environment = null);

public sealed record PerfSecond(int Second, int ActiveUsers, int Requests, int Errors, double P50, double P90, double P99);

public sealed record PerfRequestStats(string Name, string Path, int Requests, int Errors, double P50, double P90, double P99, double Max);

public sealed record PerfResult(int Requests, int Errors, double P50, double P90, double P99, double Max, TimeSpan Elapsed,
    IReadOnlyList<PerfSecond> Seconds, IReadOnlyList<PerfRequestStats> PerRequest, bool Cancelled, PerfOptions Options)
{
    public double Throughput => Elapsed.TotalSeconds > 0 ? Requests / Elapsed.TotalSeconds : 0;
    public double ErrorRate => Requests > 0 ? (double)Errors / Requests : 0;
}

/// <summary>
/// A load test: virtual users each send the chosen requests in order, again and again, through the send pipeline
/// (variables, auth, scripts and tests apply). The profile sets how many users are active each moment. A request is an
/// error when it fails to send, answers 5xx, or fails a test. Results are bucketed per second in constant memory.
/// </summary>
public sealed class PerformanceRun(SendPipeline pipeline, Workspace workspace, LocalState state, SecretVault vault)
{
    public const int MaxUsers = 1000;
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(24);

    public static PerfOptions Clamp(PerfOptions o) => o with
    {
        Users = Math.Clamp(o.Users, 1, MaxUsers),
        Duration = o.Duration < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : o.Duration > MaxDuration ? MaxDuration : o.Duration,
        SpikeUsers = Math.Clamp(o.SpikeUsers, 0, MaxUsers),
        ThinkMs = Math.Clamp(o.ThinkMs, 0, 600_000),
    };

    /// <summary>Active users at <paramref name="seconds"/> into the run.</summary>
    public static int UsersAt(PerfOptions o, double seconds) => o.Shape switch
    {
        LoadShape.RampUp when o.RampUp.TotalSeconds > 0 =>
            Math.Clamp((int)Math.Floor(o.Users * Math.Min(1, seconds / o.RampUp.TotalSeconds)), 1, o.Users),
        LoadShape.Spike when seconds >= o.SpikeAt.TotalSeconds && seconds < (o.SpikeAt + o.SpikeFor).TotalSeconds =>
            Math.Min(MaxUsers, o.Users + o.SpikeUsers),
        _ => o.Users,
    };

    sealed class Bucket
    {
        public readonly LatencyHistogram Latency = new();
        public int Requests, Errors, Users;
    }

    public async Task<PerfResult> RunAsync(PerfOptions options, IProgress<PerfSecond>? progress, CancellationToken ct)
    {
        var o = Clamp(options);
        var items = o.Paths.Select(p => workspace.Find(p) as RequestItem).OfType<RequestItem>().ToList();
        var gate = new object();
        var buckets = new SortedDictionary<int, Bucket>();
        var perRequest = items.Distinct().ToDictionary(i => i.RelativePath, i => (Item: i, Latency: new LatencyHistogram(), Errors: new int[1]));
        var total = new LatencyHistogram();
        var requests = 0;
        var errors = 0;
        var clock = Stopwatch.StartNew();
        using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var users = new List<(Task Task, CancellationTokenSource Stop)>();

        Bucket BucketAt(int second)
        {
            if (!buckets.TryGetValue(second, out var b)) buckets[second] = b = new Bucket();
            return b;
        }

        async Task User(CancellationToken stop)
        {
            while (!stop.IsCancellationRequested && items.Count > 0)
                foreach (var item in items)
                {
                    // Nothing starts once the run's time is up.
                    if (stop.IsCancellationRequested || clock.Elapsed >= o.Duration) return;
                    var started = clock.Elapsed;
                    bool failed;
                    try
                    {
                        var scopes = VariableScopes.Build(workspace, item, o.Environment, state, vault);
                        var outcome = await pipeline.RunAsync(item, item.Spec, new SendOptions(scopes, o.Environment), stop).ConfigureAwait(false);
                        failed = outcome.Response.IsError || outcome.Response.Status >= 500 || outcome.Tests.Any(t => !t.Passed && !t.Skipped);
                        outcome.Response.Body?.Dispose();
                    }
                    catch (OperationCanceledException) { return; }
                    var ms = (clock.Elapsed - started).TotalMilliseconds;
                    lock (gate)
                    {
                        var b = BucketAt((int)started.TotalSeconds);
                        b.Requests++;
                        b.Latency.Add(ms);
                        total.Add(ms);
                        requests++;
                        var pr = perRequest[item.RelativePath];
                        pr.Latency.Add(ms);
                        if (failed) { b.Errors++; errors++; pr.Errors[0]++; }
                    }
                    if (o.ThinkMs > 0)
                        try { await Task.Delay(o.ThinkMs, stop).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
        }

        var reported = -1;
        void Report(int upTo)
        {
            List<PerfSecond> ready;
            lock (gate)
                ready = buckets.Where(b => b.Key > reported && b.Key < upTo).Select(b => Second(b.Key, b.Value)).ToList();
            foreach (var s in ready) { progress?.Report(s); reported = s.Second; }
        }

        try
        {
            while (!run.IsCancellationRequested && clock.Elapsed < o.Duration)
            {
                var target = UsersAt(o, clock.Elapsed.TotalSeconds);
                users.RemoveAll(u => u.Task.IsCompleted && u.Stop.IsCancellationRequested);
                while (users.Count < target)
                {
                    var stop = CancellationTokenSource.CreateLinkedTokenSource(run.Token);
                    users.Add((Task.Run(() => User(stop.Token)), stop));
                }
                // Fewer users wanted (a spike ending): the newest stop.
                for (var i = users.Count - 1; i >= target; i--) { users[i].Stop.Cancel(); users.RemoveAt(i); }
                lock (gate) { var b = BucketAt((int)clock.Elapsed.TotalSeconds); b.Users = Math.Max(b.Users, users.Count); }
                Report((int)clock.Elapsed.TotalSeconds);
                try { await Task.Delay(100, run.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            run.Cancel();
            // Users stop at once: in-flight requests are cancelled with the run.
            try { await Task.WhenAll(users.Select(u => u.Task)).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false); }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException) { }
            foreach (var u in users) u.Stop.Dispose();
        }
        var elapsed = clock.Elapsed < o.Duration ? clock.Elapsed : o.Duration;
        Report(int.MaxValue);
        lock (gate)
        {
            var seconds = buckets.Select(b => Second(b.Key, b.Value)).ToList();
            var stats = perRequest.Values.Select(p => new PerfRequestStats(p.Item.Name, p.Item.RelativePath, (int)p.Latency.Count, p.Errors[0],
                p.Latency.Percentile(0.5), p.Latency.Percentile(0.9), p.Latency.Percentile(0.99), p.Latency.Max)).ToList();
            return new PerfResult(requests, errors, total.Percentile(0.5), total.Percentile(0.9), total.Percentile(0.99), total.Max, elapsed,
                seconds, stats, ct.IsCancellationRequested, o);
        }
    }

    static PerfSecond Second(int second, Bucket b) =>
        new(second, b.Users, b.Requests, b.Errors, b.Latency.Percentile(0.5), b.Latency.Percentile(0.9), b.Latency.Percentile(0.99));
}
