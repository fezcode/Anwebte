using System.Collections.ObjectModel;
using System.Globalization;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed record ShapeChoice(LoadShape Value, string Label);

/// <summary>A load test of a collection or folder: options, live per-second charts, totals and a per-request table.</summary>
public sealed partial class PerfPageViewModel : ObservableObject
{
    readonly WorkspaceSession _session;
    readonly FolderItem _folder;
    CancellationTokenSource? _cts;

    public static IReadOnlyList<ShapeChoice> ShapeChoices { get; } =
        [new(LoadShape.Fixed, "Fixed"), new(LoadShape.RampUp, "Ramp up"), new(LoadShape.Spike, "Spike")];
    public IReadOnlyList<ShapeChoice> Shapes => ShapeChoices;

    public PerfPageViewModel(WorkspaceSession session, FolderItem folder)
    {
        _session = session;
        _folder = folder;
    }

    public string Title => "Performance · " + _folder.Name;
    public int RequestCount => Items().Count;

    [ObservableProperty] string _users = "10";
    [ObservableProperty] string _duration = "30";
    [ObservableProperty] ShapeChoice _shape = ShapeChoices[0];
    [ObservableProperty] string _ramp = "10";
    [ObservableProperty] string _spikeAt = "10";
    [ObservableProperty] string _spikeUsers = "20";
    [ObservableProperty] string _spikeFor = "5";
    [ObservableProperty] string _think = "0";
    [ObservableProperty] bool _isRunning;
    [ObservableProperty] string _status = "";
    [ObservableProperty] PerfResult? _result;
    [ObservableProperty] IReadOnlyList<double> _throughput = [];
    [ObservableProperty] IReadOnlyList<double> _latency = [];
    [ObservableProperty] IReadOnlyList<double> _errorSeries = [];
    [ObservableProperty] IReadOnlyList<double> _userSeries = [];
    public ObservableCollection<PerfRequestStats> Rows { get; } = new();

    public bool IsRampUp => Shape.Value == LoadShape.RampUp;
    public bool IsSpike => Shape.Value == LoadShape.Spike;
    partial void OnShapeChanged(ShapeChoice value) { OnPropertyChanged(nameof(IsRampUp)); OnPropertyChanged(nameof(IsSpike)); }

    List<RequestItem> Items() => _folder.Descendants().OfType<RequestItem>().Where(r => r.Spec.Kind is RequestKinds.Http or RequestKinds.Soap).ToList();

    static int Int(string s, int fallback) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    static TimeSpan Sec(string s) => TimeSpan.FromSeconds(double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : 0);

    public async Task RunAsync()
    {
        if (IsRunning) return;
        var items = Items();
        if (items.Count == 0) { Status = "There are no HTTP requests here to load test."; return; }
        var options = PerformanceRun.Clamp(new PerfOptions(items.Select(i => i.RelativePath).ToList(), Int(Users, 1), Sec(Duration), Shape.Value,
            Sec(Ramp), Sec(SpikeAt), Int(SpikeUsers, 0), Sec(SpikeFor), Int(Think, 0), _session.ActiveEnvironment));
        IsRunning = true;
        Result = null;
        Rows.Clear();
        var seconds = new List<PerfSecond>();
        Throughput = []; Latency = []; ErrorSeries = []; UserSeries = [];
        Status = $"Running: {options.Users} users for {options.Duration.TotalSeconds:0} s";
        _cts = new CancellationTokenSource();
        var pipeline = new SendPipeline(_session.Scripts, _session.Engine, _session.Vault, _session.Cookies, _session.Workspace.Root,
            _session.Store.LoadSnapshot, _session.GrpcSender, _session.Contracts);
        var run = new PerformanceRun(pipeline, _session.Workspace, _session.State.Clone(), _session.Vault);
        var progress = new SecondProgress(s => _session.Post(() =>
        {
            seconds.Add(s);
            Throughput = seconds.Select(x => (double)x.Requests).ToList();
            Latency = seconds.Select(x => x.P90).ToList();
            ErrorSeries = seconds.Select(x => (double)x.Errors).ToList();
            UserSeries = seconds.Select(x => (double)x.ActiveUsers).ToList();
            Status = $"{s.Second + 1} s · {s.ActiveUsers} users · {s.Requests} req/s · p90 {s.P90:0} ms";
        }));
        try
        {
            var result = await Task.Run(() => run.RunAsync(options, progress, _cts.Token));
            Result = result;
            Throughput = result.Seconds.Select(x => (double)x.Requests).ToList();
            Latency = result.Seconds.Select(x => x.P90).ToList();
            ErrorSeries = result.Seconds.Select(x => (double)x.Errors).ToList();
            UserSeries = result.Seconds.Select(x => (double)x.ActiveUsers).ToList();
            foreach (var r in result.PerRequest) Rows.Add(r);
            Status = $"{result.Requests} requests in {result.Elapsed.TotalSeconds:0.#} s ({result.Throughput:0.#}/s) · {result.Errors} errors ({result.ErrorRate:P1}) · "
                + $"p50 {result.P50:0} ms · p90 {result.P90:0} ms · p99 {result.P99:0} ms" + (result.Cancelled ? " · stopped" : "");
        }
        finally
        {
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    public void Stop() => _cts?.Cancel();

    /// <summary>The result as one HTML page (secret values masked).</summary>
    public string ReportHtml() => Result is { } r ? SecretMask.FromVault(_session.Vault).Mask(PerfReport.Html(r, _folder.Name)) : "";

    sealed class SecondProgress(Action<PerfSecond> report) : IProgress<PerfSecond>
    {
        public void Report(PerfSecond value) => report(value);
    }
}
