using System.Globalization;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anwebte.App.ViewModels;

public sealed record StatTile(string Label, string Value);

/// <summary>One histogram bar: height as a fraction of the tallest, with its range and count for the tooltip and table.</summary>
public sealed record HistogramBar(double Height, string Tip, string Range, int Count);

/// <summary>Benchmark one request: N sends, C at a time, then latency percentiles and a histogram.</summary>
public sealed partial class BenchmarkPageViewModel(WorkspaceSession session, RequestItem item, RequestSpec spec) : ObservableObject
{
    CancellationTokenSource? _cts;

    public string Title => item.Name;
    public string Target => $"{spec.Method} {spec.Url}";

    [ObservableProperty] string _count = "100";
    [ObservableProperty] string _concurrency = "10";
    [ObservableProperty] bool _isRunning;
    [ObservableProperty] string _progressText = "";
    [ObservableProperty] string? _error;
    [ObservableProperty] BenchmarkResult? _result;
    [ObservableProperty] IReadOnlyList<StatTile> _tiles = [];
    [ObservableProperty] IReadOnlyList<HistogramBar> _bars = [];
    [ObservableProperty] string _statusText = "";
    [ObservableProperty] bool _showTable;
    [ObservableProperty] string _axisMin = "";
    [ObservableProperty] string _axisMax = "";

    public bool HasResult => Result is not null;
    partial void OnResultChanged(BenchmarkResult? value) => OnPropertyChanged(nameof(HasResult));

    [RelayCommand]
    async Task RunAsync()
    {
        if (IsRunning) return;
        Error = null;
        if (!long.TryParse(Count, NumberStyles.None, CultureInfo.InvariantCulture, out var big) || big < 1) { Error = "Send it at least 1 time."; return; }
        if (big > Benchmark.MaxCount) { Error = $"Send it at most {Benchmark.MaxCount.ToString("N0", CultureInfo.InvariantCulture)} times."; return; }
        var n = (int)big;
        if (!int.TryParse(Concurrency, NumberStyles.None, CultureInfo.InvariantCulture, out var c) || c < 1) { Error = "Concurrency must be at least 1."; return; }
        if (n > Benchmark.MaxCount) { Error = $"Send it at most {Benchmark.MaxCount.ToString("N0", CultureInfo.InvariantCulture)} times."; return; }
        if (c > Benchmark.MaxConcurrency) { Error = $"At most {Benchmark.MaxConcurrency} at once: more would use up this computer's connections."; return; }
        IsRunning = true;
        _cts = new CancellationTokenSource();
        var progress = new Progress<int>(done => ProgressText = $"{done} / {n}");
        ProgressText = $"0 / {n}";
        try
        {
            var (auth, owner) = Core.Auth.AuthResolver.Effective(item, spec.Auth);
            var scopes = session.ScopesFor(item);
            var bench = new Benchmark(session.Engine, session.Vault, session.Workspace.Root);
            var r = await Task.Run(() => bench.RunAsync(spec, auth, owner, scopes, new BenchmarkOptions(n, c), progress, _cts.Token));
            Show(r, n);
        }
        finally
        {
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    public void Cancel() => _cts?.Cancel();

    static string Ms(double v) => v.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " ms";

    void Show(BenchmarkResult r, int n)
    {
        Result = r;
        ProgressText = $"{r.Latencies.Count + r.Errors} / {n}";
        Tiles =
        [
            new("requests/s", r.RequestsPerSecond.ToString("0.0", CultureInfo.InvariantCulture)),
            new("p50", Ms(r.P50)), new("p90", Ms(r.P90)), new("p95", Ms(r.P95)), new("p99", Ms(r.P99)),
            new("min", Ms(r.Min)), new("mean", Ms(r.Mean)), new("max", Ms(r.Max)),
            new("errors", r.Errors.ToString(CultureInfo.InvariantCulture)),
        ];
        var tallest = r.Histogram.Count == 0 ? 1 : Math.Max(1, r.Histogram.Max(h => h.Count));
        static string Num(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        Bars = r.Histogram.Select(h =>
        {
            var range = $"{Num(h.From)}–{Num(h.To)} ms";
            return new HistogramBar((double)h.Count / tallest, $"{range}: {h.Count} request{(h.Count == 1 ? "" : "s")}", range, h.Count);
        }).ToList();
        AxisMin = r.Histogram.Count > 0 ? Ms(r.Histogram[0].From) : "";
        AxisMax = r.Histogram.Count > 0 ? Ms(r.Histogram[^1].To) : "";
        StatusText = string.Join(" · ", r.StatusCounts.OrderBy(k => k.Key).Select(k => $"{k.Key} × {k.Value}"))
                     + (r.FirstError is { } e ? (r.StatusCounts.Count > 0 ? " · " : "") + $"{r.Errors} failed: {e}" : "")
                     + (r.Cancelled ? " · cancelled" : "");
    }
}
