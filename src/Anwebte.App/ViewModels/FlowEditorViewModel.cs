using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Anwebte.Core.Flows;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>A request a Request node can run, as the picker shows it.</summary>
public sealed record FlowRequestChoice(string Path, string Name, string Method, string Label);

/// <summary>A line in the run log.</summary>
public sealed record FlowLogRow(string Node, string Text, bool IsError, string Time);

/// <summary>One output port of a node, as the canvas shows it.</summary>
public sealed record FlowPortViewModel(FlowNodeViewModel Node, string Name, int Index)
{
    public bool IsNegative => Name is "fail" or "false";
}

/// <summary>A node on the canvas. Its geometry is fixed (see the constants) so wires can be drawn without measuring.</summary>
public sealed partial class FlowNodeViewModel : ObservableObject
{
    public const double Width = 190, HeaderHeight = 26, SubtitleHeight = 22, PortRow = 20, Padding = 6;

    readonly Func<string, string?> _requestLabel;

    public FlowNodeViewModel(FlowNode node, Func<string, string?> requestLabel)
    {
        _requestLabel = requestLabel;
        Id = node.Id;
        Kind = node.Kind;
        _title = node.Title.Length > 0 ? node.Title : KindLabel(node.Kind);
        _x = node.X;
        _y = node.Y;
        _request = node.Request;
        Inputs = new Dictionary<string, string>(node.Inputs, StringComparer.Ordinal);
        _expression = node.Expression;
        _variable = node.Variable;
        _delayText = node.DelayMs.ToString(CultureInfo.InvariantCulture);
        Ports = FlowDef.PortsOf(Kind).Select((p, i) => new FlowPortViewModel(this, p, i)).ToList();
    }

    public string Id { get; }
    public FlowNodeKind Kind { get; }
    public string KindName => KindLabel(Kind);
    public IReadOnlyList<FlowPortViewModel> Ports { get; }
    public Dictionary<string, string> Inputs { get; private set; }

    [ObservableProperty] string _title;
    [ObservableProperty] double _x;
    [ObservableProperty] double _y;
    [ObservableProperty] string? _request;
    [ObservableProperty] string _expression;
    [ObservableProperty] string _variable;
    [ObservableProperty] string _delayText;
    /// <summary>"" before a run, then "ok" or "error".</summary>
    [ObservableProperty] string _status = "";
    [ObservableProperty] string _detail = "";
    [ObservableProperty] bool _isSelected;

    public bool HasInput => FlowDef.TakesInput(Kind);
    public bool HasRequest => Kind == FlowNodeKind.Request;
    public bool HasExpression => Kind is FlowNodeKind.Start or FlowNodeKind.Evaluate or FlowNodeKind.If or FlowNodeKind.ForEach or FlowNodeKind.Set;
    public bool HasVariable => Kind == FlowNodeKind.Set;
    public bool HasDelay => Kind == FlowNodeKind.Delay;
    public string ExpressionLabel => Kind switch
    {
        FlowNodeKind.Start => "Starting value (JSON or JavaScript)",
        FlowNodeKind.If => "Condition",
        FlowNodeKind.ForEach => "List to go through",
        _ => "Expression",
    };
    public bool IsOk => Status == "ok";
    public bool IsError => Status == "error";
    public double Height => HeaderHeight + SubtitleHeight + Ports.Count * PortRow + Padding;

    /// <summary>What the node does, in one line under its title.</summary>
    public string Subtitle => Kind switch
    {
        FlowNodeKind.Request => Request is { Length: > 0 } p ? _requestLabel(p) ?? "missing: " + p : "choose a request",
        FlowNodeKind.Delay => $"wait {DelayMs} ms",
        FlowNodeKind.Set => $"{(Variable.Length > 0 ? Variable : "?")} = {OneLine(Expression, "value")}",
        FlowNodeKind.Output => "keeps what reaches it",
        FlowNodeKind.Start => OneLine(Expression, "no value"),
        _ => OneLine(Expression, "value"),
    };

    public int DelayMs => int.TryParse(DelayText, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) ? Math.Clamp(ms, 0, FlowRunOptions.MaxDelayMs) : 0;

    public Point InputPoint => new(X, Y + HeaderHeight / 2);
    public Point PortPoint(string port)
    {
        var i = Ports.FirstOrDefault(p => p.Name == port)?.Index ?? 0;
        return new Point(X + Width, Y + HeaderHeight + SubtitleHeight + i * PortRow + PortRow / 2);
    }

    public bool Contains(Point p) => p.X >= X && p.X <= X + Width && p.Y >= Y && p.Y <= Y + Height;

    public void MoveBy(double dx, double dy)
    {
        X = Math.Max(0, X + dx);
        Y = Math.Max(0, Y + dy);
    }

    public void SetInputs(Dictionary<string, string> inputs)
    {
        Inputs = inputs;
        OnPropertyChanged(nameof(Inputs));
    }

    partial void OnStatusChanged(string value) { OnPropertyChanged(nameof(IsOk)); OnPropertyChanged(nameof(IsError)); }
    partial void OnRequestChanged(string? value) => OnPropertyChanged(nameof(Subtitle));
    partial void OnExpressionChanged(string value) => OnPropertyChanged(nameof(Subtitle));
    partial void OnVariableChanged(string value) => OnPropertyChanged(nameof(Subtitle));
    partial void OnDelayTextChanged(string value) => OnPropertyChanged(nameof(Subtitle));

    public FlowNode ToModel() => new()
    {
        Id = Id, Kind = Kind, Title = Title, X = Math.Round(X, 1), Y = Math.Round(Y, 1), Request = Kind == FlowNodeKind.Request ? Request : null,
        Inputs = Kind == FlowNodeKind.Request ? new Dictionary<string, string>(Inputs, StringComparer.Ordinal) : new(StringComparer.Ordinal),
        Expression = HasExpression ? Expression : "", Variable = HasVariable ? Variable : "", DelayMs = HasDelay ? DelayMs : 0,
    };

    public static string KindLabel(FlowNodeKind kind) => kind switch
    {
        FlowNodeKind.ForEach => "For each",
        _ => kind.ToString(),
    };

    static string OneLine(string text, string empty)
    {
        var line = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (line.Length == 0) return empty;
        return line.Length > 32 ? line[..31] + "…" : line;
    }
}

/// <summary>A wire, with the end points the edge layer draws between.</summary>
public sealed class FlowEdgeViewModel(FlowNodeViewModel from, string port, FlowNodeViewModel to)
{
    public FlowNodeViewModel From { get; } = from;
    public string Port { get; } = port;
    public FlowNodeViewModel To { get; } = to;
    public Point Start => From.PortPoint(Port);
    public Point End => To.InputPoint;
    public bool IsNegative => Port is "fail" or "false";
    public string Label => $"{Port} → {To.Title}";
}

/// <summary>Edits and runs one flow: nodes on a canvas, wires between their ports, an inspector and a run log.</summary>
public sealed partial class FlowEditorViewModel : ObservableObject, IDisposable
{
    readonly WorkspaceSession _session;
    readonly Action<FlowEditorViewModel> _saved;
    CancellationTokenSource? _cts;
    bool _loading;

    public FlowEditorViewModel(WorkspaceSession session, string slug, FlowDef flow, Action<FlowEditorViewModel> saved)
    {
        _session = session;
        _saved = saved;
        Slug = slug;
        _name = flow.Name;
        Requests = session.Workspace.AllItems().OfType<RequestItem>()
            .Select(r => new FlowRequestChoice(r.RelativePath, r.Name, RequestKinds.Tag(r.Spec.Kind, r.Spec.Method),
                string.Join(" / ", r.Ancestors().Reverse().Select(a => a.Name).Append(r.Name))))
            .ToList();
        _loading = true;
        foreach (var n in flow.Nodes) Track(new FlowNodeViewModel(n, RequestLabel));
        foreach (var e in flow.Edges)
            if (Find(e.From) is { } f && Find(e.To) is { } t) Edges.Add(new FlowEdgeViewModel(f, e.Port, t));
        _loading = false;
        Notes = flow.Notes.Count > 0 ? string.Join(" ", flow.Notes) : "";
    }

    public string Slug { get; }
    public string Notes { get; }
    public ObservableCollection<FlowNodeViewModel> Nodes { get; } = new();
    public ObservableCollection<FlowEdgeViewModel> Edges { get; } = new();
    public ObservableCollection<FlowLogRow> Log { get; } = new();
    public IReadOnlyList<FlowRequestChoice> Requests { get; }
    public IReadOnlyList<FlowNodeKind> Palette { get; } =
        [FlowNodeKind.Evaluate, FlowNodeKind.If, FlowNodeKind.ForEach, FlowNodeKind.Set, FlowNodeKind.Delay, FlowNodeKind.Output, FlowNodeKind.Start];

    [ObservableProperty] string _name;
    [ObservableProperty] bool _isDirty;
    [ObservableProperty] bool _isRunning;
    [ObservableProperty] string _summary = "";
    [ObservableProperty] string _outputsText = "";
    [ObservableProperty] string _message = "";
    [ObservableProperty] FlowNodeViewModel? _selected;

    /// <summary>Raised when a node moves or a wire comes or goes, for the edge layer.</summary>
    public event Action? GeometryChanged;

    public double CanvasWidth => Math.Max(1200, Nodes.Count == 0 ? 0 : Nodes.Max(n => n.X + FlowNodeViewModel.Width) + 240);
    public double CanvasHeight => Math.Max(700, Nodes.Count == 0 ? 0 : Nodes.Max(n => n.Y + n.Height) + 200);

    public IEnumerable<FlowEdgeViewModel> SelectedEdges => Selected is { } s ? Edges.Where(e => e.From == s || e.To == s) : [];

    public FlowRequestChoice? SelectedRequest
    {
        get => Selected?.Request is { } p ? Requests.FirstOrDefault(r => r.Path == p) : null;
        set
        {
            if (Selected is not { HasRequest: true } s || value is null || s.Request == value.Path) return;
            var renamed = s.Title == FlowNodeViewModel.KindLabel(FlowNodeKind.Request) || Requests.Any(r => r.Name == s.Title);
            s.Request = value.Path;
            if (renamed) s.Title = value.Name;
            OnPropertyChanged();
        }
    }

    /// <summary>The selected Request node's inputs, one "name = expression" per line.</summary>
    public string SelectedInputs
    {
        get => Selected is { } s ? string.Join("\n", s.Inputs.Select(p => $"{p.Key} = {p.Value}")) : "";
        set
        {
            if (Selected is not { HasRequest: true } s) return;
            var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in value.Split('\n'))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                if (key.Length > 0) inputs[key] = line[(eq + 1)..].Trim();
            }
            s.SetInputs(inputs);
            Touch();
        }
    }

    partial void OnSelectedChanged(FlowNodeViewModel? oldValue, FlowNodeViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        OnPropertyChanged(nameof(SelectedRequest));
        OnPropertyChanged(nameof(SelectedInputs));
        OnPropertyChanged(nameof(SelectedEdges));
        OnPropertyChanged(nameof(HasSelection));
    }

    public bool HasSelection => Selected is not null;

    partial void OnNameChanged(string value) => Touch();

    string? RequestLabel(string path) => Requests.FirstOrDefault(r => r.Path == path) is { } r ? $"{r.Method} {r.Name}" : null;

    FlowNodeViewModel? Find(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    public FlowNodeViewModel? NodeAt(Point p) => Nodes.LastOrDefault(n => n.Contains(p));

    void Track(FlowNodeViewModel node)
    {
        node.PropertyChanged += NodeChanged;
        Nodes.Add(node);
    }

    void NodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FlowNodeViewModel.X) or nameof(FlowNodeViewModel.Y):
                Touch(clearStatuses: false);
                Geometry();
                break;
            case nameof(FlowNodeViewModel.Title):
                Touch(clearStatuses: false);
                OnPropertyChanged(nameof(SelectedEdges));
                break;
            case nameof(FlowNodeViewModel.Request) or nameof(FlowNodeViewModel.Expression) or nameof(FlowNodeViewModel.Variable) or nameof(FlowNodeViewModel.DelayText):
                Touch();
                break;
        }
    }

    void Geometry()
    {
        OnPropertyChanged(nameof(CanvasWidth));
        OnPropertyChanged(nameof(CanvasHeight));
        GeometryChanged?.Invoke();
    }

    /// <summary>Marks the flow changed; a change to what the flow does clears the last run's statuses.</summary>
    void Touch(bool clearStatuses = true)
    {
        if (_loading) return;
        IsDirty = true;
        if (clearStatuses && !IsRunning) ClearRun();
    }

    void ClearRun()
    {
        foreach (var n in Nodes) { n.Status = ""; n.Detail = ""; }
        Summary = "";
    }

    /// <summary>The next free spot on the canvas, left to right in rows.</summary>
    Point FreeSpot()
    {
        for (var i = Nodes.Count; ; i++)
        {
            var p = new Point(40 + i % 3 * 220, 40 + i / 3 * 140);
            if (!Nodes.Any(n => Math.Abs(n.X - p.X) < 60 && Math.Abs(n.Y - p.Y) < 60)) return p;
        }
    }

    public FlowNodeViewModel AddNode(FlowNodeKind kind, Point? at = null)
    {
        var p = at ?? FreeSpot();
        var model = new FlowNode
        {
            Id = ToModel().NewId(FlowFiles.KindName(kind)), Kind = kind, Title = FlowNodeViewModel.KindLabel(kind), X = p.X, Y = p.Y,
            DelayMs = kind == FlowNodeKind.Delay ? 1000 : 0,
            Expression = kind switch { FlowNodeKind.Start => "{}", FlowNodeKind.If => "value.status === 200", FlowNodeKind.ForEach => "value.body", _ => "" },
            Variable = kind == FlowNodeKind.Set ? "result" : "",
        };
        var node = new FlowNodeViewModel(model, RequestLabel);
        Track(node);
        Touch();
        Geometry();
        Selected = node;
        return node;
    }

    public FlowNodeViewModel AddRequestNode(FlowRequestChoice request, Point? at = null)
    {
        var node = AddNode(FlowNodeKind.Request, at);
        node.Request = request.Path;
        node.Title = request.Name;
        OnPropertyChanged(nameof(SelectedRequest));
        return node;
    }

    /// <summary>Wires <paramref name="port"/> of <paramref name="from"/> to <paramref name="to"/>; false when the wire cannot be made.</summary>
    public bool Connect(FlowNodeViewModel from, string port, FlowNodeViewModel to)
    {
        if (!from.Ports.Any(p => p.Name == port) || !to.HasInput || from == to) return false;
        if (Edges.Any(e => e.From == from && e.Port == port && e.To == to)) return false;
        Edges.Add(new FlowEdgeViewModel(from, port, to));
        Touch();
        Geometry();
        OnPropertyChanged(nameof(SelectedEdges));
        return true;
    }

    public void Disconnect(FlowEdgeViewModel edge)
    {
        if (!Edges.Remove(edge)) return;
        Touch();
        Geometry();
        OnPropertyChanged(nameof(SelectedEdges));
    }

    public void Remove(FlowNodeViewModel node)
    {
        foreach (var e in Edges.Where(e => e.From == node || e.To == node).ToList()) Edges.Remove(e);
        node.PropertyChanged -= NodeChanged;
        Nodes.Remove(node);
        if (Selected == node) Selected = null;
        Touch();
        Geometry();
    }

    public FlowDef ToModel()
    {
        var flow = new FlowDef { Name = Name.Trim().Length > 0 ? Name.Trim() : "Untitled flow" };
        flow.Nodes.AddRange(Nodes.Select(n => n.ToModel()));
        flow.Edges.AddRange(Edges.Select(e => new FlowEdge(e.From.Id, e.Port, e.To.Id)));
        return flow;
    }

    public bool Save()
    {
        try
        {
            new FlowFiles(_session.Workspace.Root).Save(ToModel(), Slug);
            IsDirty = false;
            Message = "";
            _saved(this);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message = "Could not save the flow: " + e.Message;
            return false;
        }
    }

    public async Task RunAsync()
    {
        if (IsRunning) return;
        ClearRun();
        Log.Clear();
        OutputsText = "";
        IsRunning = true;
        _cts = new CancellationTokenSource();
        // Every stored secret, plus values scripts give secret-declared variables during the run, stay out of the log.
        var mask = SecretMask.FromVault(_session.Vault);
        var secretKeys = _session.Workspace.Globals.Concat(_session.Workspace.Environments.SelectMany(e => e.Variables))
            .Concat(_session.Workspace.AllItems().OfType<FolderItem>().SelectMany(f => f.Variables)).Where(v => v.Secret).Select(v => v.Key).ToHashSet();
        var byId = Nodes.ToDictionary(n => n.Id);
        var pipeline = new SendPipeline(_session.Scripts, _session.Engine, _session.Vault, _session.Cookies, _session.Workspace.Root,
            _session.Store.LoadSnapshot, _session.GrpcSender, _session.Contracts);
        var runner = new FlowRunner(pipeline, _session.Scripts, _session.Workspace, _session.State.Clone(), _session.Vault,
            c => { if (secretKeys.Contains(c.Key)) mask.Add(c.Value); });
        var progress = new StepProgress(step => _session.Post(() =>
        {
            var detail = mask.Mask(step.Error ?? step.Detail);
            if (byId.TryGetValue(step.NodeId, out var node))
            {
                // A node that ran more than once (in a For each) shows its last run; an error stays.
                if (node.Status != "error") node.Status = step.Error is null ? "ok" : "error";
                if (step.Error is not null || node.Detail.Length == 0 || node.Status == "ok") node.Detail = detail;
            }
            Log.Add(new FlowLogRow(mask.Mask(step.Title), detail, step.Error is not null, $"{step.Ms:0} ms"));
        }));
        var flow = ToModel();
        try
        {
            var result = await Task.Run(() => runner.RunAsync(flow, new FlowRunOptions(_session.ActiveEnvironment, Mask: mask.Mask), progress, _cts.Token));
            var failed = result.Steps.Count(s => s.Error is not null);
            var stopped = result.Cancelled ? "Stopped. " : result.Error is { } e ? mask.Mask(e) + " " : "";
            Summary = stopped + (failed > 0 ? $"{failed} step{(failed == 1 ? "" : "s")} failed · " : result.Passed ? "Passed · " : "")
                + $"{result.Steps.Count} step{(result.Steps.Count == 1 ? "" : "s")} in {result.Elapsed.TotalSeconds:0.00} s";
            var text = new StringBuilder();
            foreach (var (id, value) in result.Outputs)
                text.Append(byId.TryGetValue(id, out var n) ? n.Title : id).Append(": ").AppendLine(value?.ToJsonString(Pretty) ?? "null");
            OutputsText = mask.Mask(text.ToString().TrimEnd());
        }
        finally
        {
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    static readonly System.Text.Json.JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public void Stop() => _cts?.Cancel();

    public void Dispose() => _cts?.Cancel();

    sealed class StepProgress(Action<FlowStep> report) : IProgress<FlowStep>
    {
        public void Report(FlowStep value) => report(value);
    }
}

/// <summary>The flows of the workspace: a list on the left, the open flow's editor beside it.</summary>
public sealed partial class FlowsPageViewModel : ObservableObject, IDisposable
{
    readonly WorkspaceSession _session;
    FlowFiles Files => new(_session.Workspace.Root);

    public ObservableCollection<FlowListing> Flows { get; } = new();
    [ObservableProperty] string _newName = "";
    [ObservableProperty] string _message = "";
    [ObservableProperty] FlowEditorViewModel? _editor;
    [ObservableProperty] FlowListing? _current;

    public FlowsPageViewModel(WorkspaceSession session)
    {
        _session = session;
        Refresh();
        if (Flows.FirstOrDefault(f => f.Error is null) is { } first) Open(first);
    }

    public void Refresh()
    {
        Flows.Clear();
        try { foreach (var f in Files.List()) Flows.Add(f); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "Could not read the flows folder: " + e.Message; }
        if (Editor is not null) Current = Flows.FirstOrDefault(f => f.Slug == Editor.Slug);
    }

    public void NewFlow()
    {
        var flow = new FlowDef { Name = NewName.Trim().Length > 0 ? NewName.Trim() : "New flow" };
        flow.Nodes.Add(new FlowNode { Id = "start", Kind = FlowNodeKind.Start, Title = "Start", X = 40, Y = 40, Expression = "{}" });
        try
        {
            var slug = Files.Save(flow);
            if (!Leave()) { Files.Delete(slug); return; }
            NewName = "";
            Editor = new FlowEditorViewModel(_session, slug, Files.Load(slug)!, _ => Refresh());
            Refresh();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "Could not create the flow: " + e.Message; }
    }

    public void Open(FlowListing listing)
    {
        if (Editor?.Slug == listing.Slug) return;
        Message = "";
        try
        {
            if (Files.Load(listing.Slug) is not { } flow) { Message = $"{listing.Name} is gone."; Refresh(); return; }
            if (!Leave()) { Current = Flows.FirstOrDefault(f => f.Slug == Editor?.Slug); return; }
            Editor = new FlowEditorViewModel(_session, listing.Slug, flow, _ => Refresh());
            Current = Flows.FirstOrDefault(f => f.Slug == listing.Slug);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Message = e.Message; }
    }

    public void DeleteFlow(FlowListing listing)
    {
        if (Editor?.Slug == listing.Slug)
        {
            Editor.Dispose();
            Editor = null;
        }
        try { Files.Delete(listing.Slug); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "Could not delete the flow: " + e.Message; }
        Refresh();
    }

    /// <summary>Leaving a flow keeps its changes; when they cannot be saved it stays open and says why (false).</summary>
    bool Leave()
    {
        if (Editor is null) return true;
        if (Editor.IsDirty && !Editor.Save())
        {
            Message = $"{Editor.Name} stays open: {Editor.Message}";
            return false;
        }
        Editor.Dispose();
        return true;
    }

    public void Dispose()
    {
        Leave();
        Editor = null;
    }
}

/// <summary>"For each" for <see cref="FlowNodeKind.ForEach"/>, the name otherwise (palette buttons).</summary>
public sealed class FlowKindLabel : Avalonia.Data.Converters.IValueConverter
{
    public static readonly FlowKindLabel Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is FlowNodeKind k ? "+ " + FlowNodeViewModel.KindLabel(k) : value;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
