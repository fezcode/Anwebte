using System.Globalization;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.Flows;

/// <summary>A flow file as a list shows it; <see cref="Error"/> is set when the file does not load.</summary>
public sealed record FlowListing(string Slug, string Name, string? Error);

/// <summary>Reads and writes <c>flows/&lt;slug&gt;.flow.piml</c> in a workspace.</summary>
public sealed partial class FlowFiles(string workspaceRoot)
{
    public const string Folder = "flows";
    public const string Extension = ".flow.piml";
    const int MaxNodes = 2000;
    const long MaxFileBytes = 8 * 1024 * 1024;

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex SlugShape();

    public string Directory => Path.Combine(workspaceRoot, Folder);

    string? PathOf(string slug) => SlugShape().IsMatch(slug) ? Path.Combine(Directory, slug + Extension) : null;

    public IReadOnlyList<FlowListing> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var list = new List<FlowListing>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*" + Extension).Order(StringComparer.Ordinal))
        {
            var slug = Path.GetFileName(file)[..^Extension.Length];
            if (!SlugShape().IsMatch(slug)) continue;
            try { list.Add(new FlowListing(slug, Load(slug)?.Name ?? slug, null)); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { list.Add(new FlowListing(slug, slug, e.Message)); }
        }
        return list;
    }

    /// <summary>The flow, or null when there is none under that slug. A file that does not parse throws <see cref="InvalidDataException"/>.</summary>
    public FlowDef? Load(string slug)
    {
        if (PathOf(slug) is not { } path || !File.Exists(path)) return null;
        if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException($"{slug}{Extension} is larger than {MaxFileBytes / (1024 * 1024)} MB.");
        PimlObject root;
        try { root = Piml.Piml.Parse(File.ReadAllText(path)); }
        catch (PimlException e) { throw new InvalidDataException($"{slug}{Extension} is not valid PIML: {e.Message}", e); }
        return Read(root, slug);
    }

    /// <summary>Saves the flow under <paramref name="slug"/>, or under a new slug from its name; returns the slug.</summary>
    public string Save(FlowDef flow, string? slug = null)
    {
        System.IO.Directory.CreateDirectory(Directory);
        if (slug is null || PathOf(slug) is null)
            slug = Slug.Unique(Slug.From(flow.Name), s => File.Exists(Path.Combine(Directory, s + Extension)));
        AtomicFile.WriteAllText(PathOf(slug)!, Write(flow));
        return slug;
    }

    public void Delete(string slug)
    {
        if (PathOf(slug) is { } path && File.Exists(path)) File.Delete(path);
    }

    public static string Write(FlowDef flow)
    {
        var nodes = new PimlArray();
        foreach (var n in flow.Nodes)
        {
            var o = new PimlObject { { "id", new PimlString(n.Id) }, { "kind", new PimlString(KindName(n.Kind)) } };
            if (n.Title.Length > 0) PutExact(o, "title", n.Title);
            o.Add("x", new PimlFloat(Math.Round(n.X, 1)));
            o.Add("y", new PimlFloat(Math.Round(n.Y, 1)));
            if (!string.IsNullOrEmpty(n.Request)) PutExact(o, "request", n.Request);
            if (n.Inputs.Count > 0) o.Add("inputs", RowsToPiml(n.Inputs.Select(p => new KeyValueRow(p.Key, p.Value))));
            if (n.Expression.Length > 0) PutExact(o, "expression", n.Expression);
            if (n.Variable.Length > 0) PutExact(o, "variable", n.Variable);
            if (n.DelayMs > 0) o.Add("delay", n.DelayMs);
            nodes.Add(o);
        }
        var edges = new PimlArray();
        foreach (var e in flow.Edges)
            edges.Add(new PimlObject { { "from", new PimlString(e.From) }, { "port", new PimlString(e.Port) }, { "to", new PimlString(e.To) } });
        var root = new PimlObject { { "anwebte", 1 }, { "name", new PimlString(flow.Name) } };
        if (nodes.Count > 0) root.Add("nodes", nodes);
        if (edges.Count > 0) root.Add("edges", edges);
        return Piml.Piml.Write(root);
    }

    public static FlowDef Read(PimlObject root, string slug)
    {
        var flow = new FlowDef { Name = Str(root, "name") ?? slug };
        foreach (var o in Items(root, "nodes"))
        {
            var id = Str(o, "id") ?? "";
            var kindName = Str(o, "kind") ?? "";
            if (id.Length == 0) { flow.Notes.Add("Skipped a node without an id."); continue; }
            if (ParseKind(kindName) is not { } kind) { flow.Notes.Add($"Skipped node \"{id}\": \"{kindName}\" is not a node kind."); continue; }
            if (flow.Node(id) is not null) { flow.Notes.Add($"Skipped node \"{id}\": the id is used twice."); continue; }
            if (flow.Nodes.Count >= MaxNodes) { flow.Notes.Add($"Skipped nodes after the first {MaxNodes}."); break; }
            var n = new FlowNode
            {
                Id = id, Kind = kind, Title = Exact(o, "title") ?? id, X = Number(o, "x"), Y = Number(o, "y"),
                Request = Exact(o, "request"), Expression = Exact(o, "expression") ?? "", Variable = Exact(o, "variable") ?? "",
                DelayMs = (int)Math.Clamp(Long(o, "delay") ?? 0, 0, int.MaxValue),
            };
            foreach (var row in Rows(o, "inputs"))
                if (row.Key.Length > 0) n.Inputs[row.Key] = row.Value;
            flow.Nodes.Add(n);
        }
        foreach (var o in Items(root, "edges"))
        {
            var from = Str(o, "from") ?? "";
            var port = Str(o, "port") ?? "out";
            var to = Str(o, "to") ?? "";
            var source = flow.Node(from);
            if (source is null || flow.Node(to) is null)
            {
                flow.Notes.Add($"Skipped a wire from \"{from}\" to \"{to}\": {(source is null ? from : to)} is not a node here.");
                continue;
            }
            if (!FlowDef.PortsOf(source.Kind).Contains(port)) { flow.Notes.Add($"Skipped a wire from \"{from}\": it has no \"{port}\" port."); continue; }
            var edge = new FlowEdge(from, port, to);
            if (!flow.Edges.Contains(edge)) flow.Edges.Add(edge);
        }
        return flow;
    }

    static double Number(PimlObject o, string key) =>
        Str(o, key) is { } s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;

    public static string KindName(FlowNodeKind kind) => kind.ToString().ToLowerInvariant();

    public static FlowNodeKind? ParseKind(string name) =>
        Enum.TryParse<FlowNodeKind>(name, ignoreCase: true, out var k) && Enum.IsDefined(k) && !int.TryParse(name, out _) ? k : null;
}
