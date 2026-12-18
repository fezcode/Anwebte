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
    List<IReadOnlyDictionary<string, string>>? _data;
    RunResult? _result;

    public RunnerPageViewModel(WorkspaceSession session, FolderItem start)
    {
        _session = session;
        _start = start;
        _store = new RunStore(System.IO.Path.Combine(session.StateDir, "runs"));
        foreach (var r in Collect(start)) Requests.Add(new RunnerRequestRow(r));
        LoadRecent();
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
        _data = null;
        DataError = null;
        DataSummary = "";
        DataPreview = [];
        if (value.Trim().Length == 0) return;
        try
        {
            _data = DataFile.Load(value.Trim(), _session.Workspace.Root);
            var columns = _data.FirstOrDefault()?.Keys.ToList() ?? [];
            DataSummary = $"{_data.Count} row{(_data.Count == 1 ? "" : "s")} · {string.Join(", ", columns)}";
            DataPreview = _data.Take(5).Select(r => string.Join(", ", r.Values)).ToList();
            if (Iterations == "1" || _data.Count > 0) Iterations = _data.Count.ToString(CultureInfo.InvariantCulture);
        }
        catch (DataFileException e) { DataError = e.Message; }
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
        var pipeline = new SendPipeline(_session.Scripts, _session.Engine, _session.Vault, _session.Cookies, _session.Workspace.Root, _session.Store.LoadSnapshot);
        var runner = new CollectionRunner(pipeline, _session.Workspace, _session.State, _session.Vault, a => _session.Post(() => { a(); _session.SaveState(); _session.Vault.Save(); }));
        var progress = new StepProgress(step => _session.Post(() => Steps.Add(new RunStepRow(step, iterations))));
        try
        {
            var result = await Task.Run(() => runner.RunAsync(new RunOptions(paths, iterations, delay, StopOnFailure, KeepValues, _data, Environment: env), progress, _cts.Token));
            Show(result);
            try { _store.Save(result); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _session.ReportError("Could not keep the run: " + e.Message); }
            LoadRecent();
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
        Summary = $"{result.Steps.Count} request{(result.Steps.Count == 1 ? "" : "s")} · {result.TestsPassed} of {result.TestsTotal} tests passed"
                  + (result.RequestsFailed > 0 ? $" · {result.RequestsFailed} failed to send" : "")
                  + $" · {result.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s"
                  + (result.Cancelled ? " · cancelled" : "") + (result.StoppedReason is { } why ? " · " + why : "");
        Passed = result.Passed;
        OnPropertyChanged(nameof(HasResult));
    }

    void LoadRecent()
    {
        RecentRuns.Clear();
        foreach (var r in _store.List().Where(r => r.Name == (_start.Collection?.Name ?? _start.Name)).Take(20)) RecentRuns.Add(r);
    }

    public void ShowRun(RunSummary summary)
    {
        if (_store.Load(summary.Id) is not { } r) return;
        Steps.Clear();
        Show(r);
    }

    /// <summary>The current result as a report (json, junit or html), or null before a run.</summary>
    public string? ExportText(string kind) => _result is null ? null : kind switch
    {
        "junit" => JUnitReport.Write(_result),
        "html" => HtmlReport.Write(_result),
        _ => JsonReport.Write(_result),
    };

    sealed class StepProgress(Action<RunStep> report) : IProgress<RunStep> { public void Report(RunStep value) => report(value); }
}
