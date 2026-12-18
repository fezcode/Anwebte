using Anwebte.Core.Model;
using Anwebte.Core.Query;
using Anwebte.Core.State;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>Something to compare the current response against.</summary>
public sealed record DiffSource(string Label, string Text, string Language);

/// <summary>One changed path, side by side.</summary>
public sealed record DiffRow(string Path, DiffKind Kind, string Left, string Right)
{
    public string Marker => Kind switch { DiffKind.Added => "+", DiffKind.Removed => "−", DiffKind.Changed => "~", _ => " " };
    public string BrushKey => Kind switch { DiffKind.Added => "StatusOk", DiffKind.Removed => "StatusServerError", _ => "StatusRedirect" };
}

/// <summary>One line of a line diff.</summary>
public sealed record DiffLineRow(DiffKind Kind, string Text)
{
    public string Marker => Kind switch { DiffKind.Added => "+", DiffKind.Removed => "−", _ => " " };
    public string BrushKey => Kind switch { DiffKind.Added => "StatusOk", DiffKind.Removed => "StatusServerError", _ => "MutedInk" };
}

/// <summary>The response pane's Diff tab: the current body against the previous response, a saved example or a history entry.</summary>
public sealed partial class ResponseDiffViewModel : ObservableObject
{
    readonly string _current;
    readonly string _language;

    public ResponseDiffViewModel(string current, string language, IReadOnlyList<DiffSource> sources)
    {
        _current = current;
        _language = language;
        Sources = sources;
        _selectedSource = sources.FirstOrDefault();
        // The first comparison runs where the view model is built (off the UI thread, see RequestTabViewModel).
        if (_selectedSource is { } first) Apply(Compute(first, ""));
        else Apply(null);
    }

    /// <summary>Builds the sources for a response: previous response in the tab, the request's examples, its recent history.</summary>
    public static ResponseDiffViewModel For(ResponseViewModel response, (string Text, string Language)? previous,
        IReadOnlyList<ExampleSpec> examples, IEnumerable<HistoryEntry> history, Core.Run.Snapshot? snapshot = null)
    {
        var sources = new List<DiffSource>();
        if (previous is { } p) sources.Add(new DiffSource("Previous response", p.Text, p.Language));
        if (snapshot is not null) sources.Add(new DiffSource("Snapshot", snapshot.Body, snapshot.Language));
        foreach (var e in examples) sources.Add(new DiffSource("Example: " + e.Name, e.Body, e.Language));
        foreach (var h in history.Where(h => h.BodyHead is not null).Take(10))
            sources.Add(new DiffSource($"History: {h.At.LocalDateTime:MMM d HH:mm:ss} · {(h.Status?.ToString() ?? "error")}", h.BodyHead!, response.Language));
        return new ResponseDiffViewModel(response.RawText ?? "", response.Language, sources);
    }

    CancellationTokenSource? _cts;
    Task _pending = Task.CompletedTask;

    /// <summary>Completes when the latest requested comparison has been applied.</summary>
    public Task Settled => _pending;
    [ObservableProperty] bool _isComparing;
    public IReadOnlyList<DiffSource> Sources { get; }
    public bool HasSources => Sources.Count > 0;

    [ObservableProperty] DiffSource? _selectedSource;
    [ObservableProperty] string _ignorePaths = "";
    [ObservableProperty] IReadOnlyList<DiffEntry> _entries = [];
    [ObservableProperty] IReadOnlyList<DiffRow> _rows = [];
    [ObservableProperty] IReadOnlyList<DiffLineRow> _lineRows = [];
    [ObservableProperty] string _summary = "";
    [ObservableProperty] bool _isLineMode;

    partial void OnSelectedSourceChanged(DiffSource? value) => Schedule(TimeSpan.Zero);
    // Typing in the ignore box waits for a pause before re-comparing.
    partial void OnIgnorePathsChanged(string value) => Schedule(TimeSpan.FromMilliseconds(250));

    /// <summary>Cancels any comparison in flight and starts a new one on the thread pool; results are applied on the caller's context.</summary>
    void Schedule(TimeSpan delay)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var source = SelectedSource;
        var ignore = IgnorePaths;
        _pending = RunAsync(source, ignore, delay, cts.Token);
    }

    async Task RunAsync(DiffSource? source, string ignore, TimeSpan delay, CancellationToken ct)
    {
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            if (source is null) { Apply(null); return; }
            IsComparing = true;
            var result = await Task.Run(() => Compute(source, ignore), ct);
            if (!ct.IsCancellationRequested) Apply(result);
        }
        catch (OperationCanceledException) { }
        finally { if (!ct.IsCancellationRequested) IsComparing = false; }
    }

    DiffResult Compute(DiffSource source, string ignore)
    {
        var ignored = ignore.Split([',', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // The language of the current response wins; a source saved as text still compares structurally if it parses.
        var language = _language is "json" or "xml" ? _language : source.Language;
        return StructuralDiff.Compare(source.Text, _current, language, ignored);
    }

    void Apply(DiffResult? result)
    {
        if (result is null)
        {
            Entries = [];
            Rows = [];
            LineRows = [];
            Summary = Sources.Count == 0 ? "Nothing to compare yet: send again, save an example, or keep history on." : "";
            return;
        }
        Entries = result.Entries;
        Rows = result.Entries.Where(e => e.Kind != DiffKind.Same).Select(e => new DiffRow(e.Path, e.Kind, e.Left ?? "", e.Right ?? "")).ToList();
        LineRows = result.Lines.Select(l => new DiffLineRow(l.Kind, l.Text)).ToList();
        IsLineMode = result.Mode == DiffMode.Lines;
        Summary = result.Summary;
    }
}
