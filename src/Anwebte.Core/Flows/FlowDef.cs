namespace Anwebte.Core.Flows;

/// <summary>What a flow node does with the value that reaches it.</summary>
public enum FlowNodeKind { Start, Request, Evaluate, If, ForEach, Delay, Set, Output }

/// <summary>One box on the flow canvas.</summary>
public sealed class FlowNode
{
    public string Id { get; set; } = "";
    public FlowNodeKind Kind { get; set; }
    public string Title { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>Request nodes: the workspace-relative path of the request file.</summary>
    public string? Request { get; set; }
    /// <summary>Request nodes: local variables set from expressions over the incoming value before the send.</summary>
    public Dictionary<string, string> Inputs { get; set; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Start: the starting value (JSON, or a JavaScript expression). Evaluate, If, ForEach, Set: a JavaScript expression
    /// over <c>value</c> (what reached the node) and <c>vars</c> (the flow's variables).
    /// </summary>
    public string Expression { get; set; } = "";
    /// <summary>Set nodes: the flow variable to set.</summary>
    public string Variable { get; set; } = "";
    /// <summary>Delay nodes: how long to wait.</summary>
    public int DelayMs { get; set; }

    public FlowNode Clone() => new()
    {
        Id = Id, Kind = Kind, Title = Title, X = X, Y = Y, Request = Request,
        Inputs = new Dictionary<string, string>(Inputs, StringComparer.Ordinal), Expression = Expression, Variable = Variable, DelayMs = DelayMs,
    };
}

/// <summary>A wire from one output port of a node to another node.</summary>
public sealed record FlowEdge(string From, string Port, string To);

/// <summary>A flow: requests and logic wired together, kept in <c>flows/&lt;slug&gt;.flow.piml</c>.</summary>
public sealed class FlowDef
{
    public string Name { get; set; } = "";
    public List<FlowNode> Nodes { get; set; } = [];
    public List<FlowEdge> Edges { get; set; } = [];
    /// <summary>What loading skipped (unknown node kinds, duplicate ids, wires to nowhere). Never saved.</summary>
    public List<string> Notes { get; } = [];

    public FlowNode? Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    public static IReadOnlyList<string> PortsOf(FlowNodeKind kind) => kind switch
    {
        FlowNodeKind.Request => ["success", "fail"],
        FlowNodeKind.If => ["true", "false"],
        FlowNodeKind.ForEach => ["each", "done"],
        FlowNodeKind.Output => [],
        _ => ["out"],
    };

    public static bool TakesInput(FlowNodeKind kind) => kind != FlowNodeKind.Start;

    /// <summary>An id not used by any node yet, from a prefix ("request-3").</summary>
    public string NewId(string prefix)
    {
        for (var i = 1; ; i++)
        {
            var id = $"{prefix}-{i}";
            if (Node(id) is null) return id;
        }
    }
}
