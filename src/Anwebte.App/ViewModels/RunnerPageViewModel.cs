using Anwebte.Protocols;
using System.Collections.ObjectModel;
using System.Globalization;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anwebte.App.ViewModels;

public sealed partial class RunnerRequestRow(RequestItem item) : ObservableObject
{
    public RequestItem Item { get; } = item;
    public string Name => Item.Name;
    public string Method => Item.Spec.Method;
    public string Path => Item.Parent is { } p && p is not CollectionItem ? p.Name + " / " : "";
    [ObservableProperty] bool _include = true;
}

/// <summary>One request of a run as the runner page lists it.</summary>
public sealed record RunStepRow(RunStep Step, int Iterations)
{
    public string Name => Step.Name;
    public string IterationText => Iterations > 1 ? (Step.Iteration + 1).ToString(CultureInfo.InvariantCulture) : "";
    public string Target => $"{Step.Method} {Step.Url}";
    public string StatusText => Step.Skipped ? "skipped" : Step.Error ?? $"{Step.Status} {Step.Reason}".Trim();
    public string StatusBrushKey => Step.Skipped ? "MutedInk" : Step.Error is not null ? "StatusServerError"
        : Step.Status switch { < 300 => "StatusOk", < 400 => "StatusRedirect", < 500 => "StatusClientError", _ => "StatusServerError" };
    public string TimeText => $"{Step.Ms:0} ms";
    public IReadOnlyList<TestRow> Tests => Step.Tests.Select(t => new TestRow(t.Name, t.Passed, t.Skipped, t.Error, t.Source)).ToList();
    public string TestsText => Step.Tests.Count == 0 ? "" : $"{Step.Tests.Count(t => t.Passed)}/{Step.Tests.Count(t => !t.Skipped)}";
    public IReadOnlyList<ConsoleLine> Console => Step.Console.Select(c => new ConsoleLine(c.At, c.Level, c.Text, c.Source)).ToList();
    public bool HasConsole => Step.Console.Count > 0;
}

/// <summary>The collection runner: pick and order requests, iterations, data, then watch the run and keep its report.</summary>
public sealed partial class RunnerPageViewModel : ObservableObject
{
    readonly WorkspaceSession _session;
    readonly FolderItem _start;
    readonly RunStore _store;
    CancellationTokenSource? _cts;
    CancellationTokenSource? _dataCts;
    List<IReadOnlyDictionary<string, string>>? _data;
    RunResult? _result;
    SecretMask _mask = new();

    /// <summary>Completes when the data file named in <see cref="DataPath"/> has been read (or failed).</summary>
    public Task DataLoaded { get; private set; } = Task.CompletedTask;
    /// <summary>Completes when the recent runs list has been read.</summary>
    public Task RecentLoaded { get; private set; } = Task.CompletedTask;

    public RunnerPageViewModel(WorkspaceSession session, FolderItem start)
    {
        _session = session;
        _start = start;
        _store = new RunStore(System.IO.Path.Combine(session.StateDir, "runs"));
        foreach (var r in Collect(start)) Requests.Add(new RunnerRequestRow(r));
        RecentLoaded = LoadRecentAsync();
    }

    static IEnumerable<RequestItem> Collect(FolderItem f)
    {
        foreach (var c in f.Children)
            if (c is RequestItem r) yield return r;
            else if (c is FolderItem sub) foreach (var x in Collect(sub)) yield return x;
    }

    public string Title => _start.Name;
    public string EnvironmentName => _session.ActiveEnvironment?.Name ?? "No environment";
    public ObservableCollection<RunnerRequestRow> Requests { get; } = new();
    public ObservableCollection<RunStepRow> Steps { get; } = new();
    public ObservableCollection<RunSummary> RecentRuns { get; } = new();

    [ObservableProperty] string _iterations = "1";
    [ObservableProperty] string _delay = "0";
    [ObservableProperty] string _dataPath = "";
    [ObservableProperty] string? _dataError;
    [ObservableProperty] string _dataSummary = "";
    [ObservableProperty] IReadOnlyList<string> _dataPreview = [];
    [ObservableProperty] bool _stopOnFailure;
    [ObservableProperty] bool _keepValues = true;
    [ObservableProperty] bool _isRunning;
    [ObservableProperty] string _summary = "";
    [ObservableProperty] bool _passed;
    [ObservableProperty] string? _error;

    public bool HasResult => _result is not null;

    public void MoveUp(RunnerRequestRow row) { var i = Requests.IndexOf(row); if (i > 0) Requests.Move(i, i - 1); }
    public void MoveDown(RunnerRequestRow row) { var i = Requests.IndexOf(row); if (i >= 0 && i < Requests.Count - 1) Requests.Move(i, i + 1); }

    partial void OnDataPathChanged(string value)
    {
        _dataCts?.Cancel();
        var cts = _dataCts = new CancellationTokenSource();
        _data = null;
        DataError = null;
        DataSummary = "";
        DataPreview = [];
        DataLoaded = value.Trim().Length == 0 ? Task.CompletedTask : LoadDataAsync(value.Trim(), cts.Token);
    }

    /// <summary>Reads and parses the data file on the thread pool, after a pause in typing.</summary>
    async Task LoadDataAsync(string path, CancellationToken ct)
    {
        try
        {
            await Task.Delay(200, ct);
            var root = _session.Workspace.Root;
            var data = await Task.Run(() => DataFile.Load(path, root), ct);
            if (ct.IsCancellationRequested) return;
            _data = data;
            var columns = data.FirstOrDefault()?.Keys.ToList() ?? [];
            DataSummary = $"{data.Count.ToString("N0", CultureInfo.InvariantCulture)} row{(data.Count == 1 ? "" : "s")} · {string.Join(", ", columns)}";
            DataPreview = data.Take(5).Select(r => string.Join(", ", r.Values)).ToList();
            if (data.Count > 0) Iterations = data.Count.ToString(CultureInfo.InvariantCulture);
        }
        catch (OperationCanceledException) { }
        catch (DataFileException e) { if (!ct.IsCancellationRequested) DataError = e.Message; }
    }

    [RelayCommand]
    async Task RunAsync()
    {
        if (IsRunning) return;
        Error = null;
        if (!int.TryParse(Iterations, NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) || iterations < 1) { Error = "Iterations must be at least 1."; return; }
        if (!int.TryParse(Delay, NumberStyles.None, CultureInfo.InvariantCulture, out var delay)) { Error = "The delay is a number of milliseconds."; return; }
        var paths = Requests.Where(r => r.Include).Select(r => r.Item.RelativePath).ToList();
        if (paths.Count == 0) { Error = "Pick at least one request."; return; }
        if (DataError is not null) { Error = "Fix the data file first."; return; }

        IsRunning = true;
        Steps.Clear();
        _result = null;
        OnPropertyChanged(nameof(HasResult));
        _cts = new CancellationTokenSource();
        var env = _session.ActiveEnvironment;
        // Every stored secret, plus values scripts give secret-declared variables during the run, stay out of reports.
        var mask = _mask = SecretMask.FromVault(_session.Vault);
        var secretKeys = _session.Workspace.Globals.Concat(_session.Workspace.Environments.SelectMany(e => e.Variables))
            .Concat(_session.Workspace.AllItems().OfType<FolderItem>().SelectMany(f => f.Variables)).Where(v => v.Secret).Select(v => v.Key).ToHashSet();
        var pipeline = new SendPipeline(_session.Scripts, _session.Engine, _session.Vault, _session.Cookies, _session.Workspace.Root, _session.Store.LoadSnapshot, _session.GrpcSender, _session.Contracts);
        // The run reads a copy of local state (the UI keeps changing the original) and writes its changes back on the UI thread.
        var runner = new CollectionRunner(pipeline, _session.Workspace, _session.State.Clone(), _session.Vault,
            a => _session.Post(() => { a(); _session.SaveState(); _session.Vault.Save(); }),
            persistTo: _session.State,
            onChange: c => { if (secretKeys.Contains(c.Key)) mask.Add(c.Value); },
            streams: new StreamStepRunner(_session.Engine, _session.Scripts, _session.Vault, _session.Cookies, _session.Workspace.Root, _session.Grpc));
        var progress = new StepProgress(step => _session.Post(() => Steps.Add(new RunStepRow(mask.Mask(new RunResult { Steps = [step] }).Steps[0], iterations))));
        try
        {
            var result = await Task.Run(() => runner.RunAsync(new RunOptions(paths, iterations, delay, StopOnFailure, KeepValues, _data, Environment: env), progress, _cts.Token));
            Show(result);
            var kept = mask.Mask(result);
            try { await Task.Run(() => _store.Save(kept)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _session.ReportError("Could not keep the run: " + e.Message); }
            await LoadRecentAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = "The run stopped: " + e.Message;
        }
        finally
        {
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    public void Cancel() => _cts?.Cancel();

    void Show(RunResult result)
    {
        _result = result;
        if (Steps.Count != result.Steps.Count)
        {
            Steps.Clear();
            foreach (var s in result.Steps) Steps.Add(new RunStepRow(s, result.Iterations));
        }
        result = _mask.Mask(result);
        Summary = $"{result.Steps.Count} request{(result.Steps.Count == 1 ? "" : "s")} · {result.TestsPassed} of {result.TestsTotal} tests passed"
                  + (result.RequestsFailed > 0 ? $" · {result.RequestsFailed} failed to send" : "")
                  + $" · {result.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s"
                  + (result.Cancelled ? " · cancelled" : "") + (result.StoppedReason is { } why ? " · " + why : "");
        Passed = result.Passed;
        OnPropertyChanged(nameof(HasResult));
    }

    public async Task DeleteRunAsync(RunSummary run)
    {
        await Task.Run(() => _store.Delete(run.Id));
        await LoadRecentAsync();
    }

    public async Task ClearRunsAsync()
    {
        await Task.Run(_store.Clear);
        await LoadRecentAsync();
    }

    async Task LoadRecentAsync()
    {
        var name = _start.Collection?.Name ?? _start.Name;
        var list = await Task.Run(() => _store.List().Where(r => r.Name == name).Take(20).ToList());
        RecentRuns.Clear();
        foreach (var r in list) RecentRuns.Add(r);
    }

    public async Task ShowRunAsync(RunSummary summary)
    {
        if (await Task.Run(() => _store.Load(summary.Id)) is not { } r) return;
        _mask = SecretMask.FromVault(_session.Vault);
        Steps.Clear();
        Show(r);
    }

    public void ShowRun(RunSummary summary) => ShowRunAsync(summary).GetAwaiter().GetResult();

    /// <summary>The current result as a report (json, junit or html) with secrets masked, built off the UI thread; null before a run.</summary>
    public async Task<string?> ExportTextAsync(string kind)
    {
        if (_result is not { } result) return null;
        var mask = _mask;
        return await Task.Run(() =>
        {
            var masked = mask.Mask(result);
            return mask.Mask(kind switch
            {
                "junit" => JUnitReport.Write(masked),
                "html" => HtmlReport.Write(masked),
                _ => JsonReport.Write(masked),
            });
        });
    }

    sealed class StepProgress(Action<RunStep> report) : IProgress<RunStep> { public void Report(RunStep value) => report(value); }
}
