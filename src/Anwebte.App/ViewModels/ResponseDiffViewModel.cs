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
        Recompute();
    }

    /// <summary>Builds the sources for a response: previous response in the tab, the request's examples, its recent history.</summary>
    public static ResponseDiffViewModel For(ResponseViewModel response, (string Text, string Language)? previous,
        IReadOnlyList<ExampleSpec> examples, IEnumerable<HistoryEntry> history)
    {
        var sources = new List<DiffSource>();
        if (previous is { } p) sources.Add(new DiffSource("Previous response", p.Text, p.Language));
        foreach (var e in examples) sources.Add(new DiffSource("Example: " + e.Name, e.Body, e.Language));
        foreach (var h in history.Where(h => h.BodyHead is not null).Take(10))
            sources.Add(new DiffSource($"History: {h.At.LocalDateTime:MMM d HH:mm:ss} · {(h.Status?.ToString() ?? "error")}", h.BodyHead!, response.Language));
        return new ResponseDiffViewModel(response.RawText ?? "", response.Language, sources);
    }

    public IReadOnlyList<DiffSource> Sources { get; }
    public bool HasSources => Sources.Count > 0;

    [ObservableProperty] DiffSource? _selectedSource;
    [ObservableProperty] string _ignorePaths = "";
    [ObservableProperty] IReadOnlyList<DiffEntry> _entries = [];
    [ObservableProperty] IReadOnlyList<DiffRow> _rows = [];
    [ObservableProperty] IReadOnlyList<DiffLineRow> _lineRows = [];
    [ObservableProperty] string _summary = "";
    [ObservableProperty] bool _isLineMode;

    partial void OnSelectedSourceChanged(DiffSource? value) => Recompute();
    partial void OnIgnorePathsChanged(string value) => Recompute();

    void Recompute()
    {
        if (SelectedSource is not { } source)
        {
            Entries = [];
            Rows = [];
            LineRows = [];
            Summary = Sources.Count == 0 ? "Nothing to compare yet: send again, save an example, or keep history on." : "";
            return;
        }
        var ignored = IgnorePaths.Split([',', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // The language of the current response wins; a source saved as text still compares structurally if it parses.
        var language = _language is "json" or "xml" ? _language : source.Language;
        var result = StructuralDiff.Compare(source.Text, _current, language, ignored);
        Entries = result.Entries;
        Rows = result.Entries.Where(e => e.Kind != DiffKind.Same).Select(e => new DiffRow(e.Path, e.Kind, e.Left ?? "", e.Right ?? "")).ToList();
        LineRows = result.Lines.Select(l => new DiffLineRow(l.Kind, l.Text)).ToList();
        IsLineMode = result.Mode == DiffMode.Lines;
        Summary = result.Summary;
    }
}
