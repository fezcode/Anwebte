using Anwebte.Core.Storage;
using Piml;

namespace Anwebte.Core.State;

/// <summary>Per-workspace state that never goes into the workspace: active environment, current values, open tabs.</summary>
public sealed class LocalState
{
    public const string FileName = "state.piml";

    public string? Environment { get; set; }
    /// <summary>scope id (e.g. "env:local", "globals", "vars:collections/a") → key → current value.</summary>
    public Dictionary<string, Dictionary<string, string>> Current { get; set; } = new(StringComparer.Ordinal);
    public List<string> Tabs { get; set; } = new();
    public string? ActiveTab { get; set; }

    /// <summary>A deep copy, for readers on another thread (a run) while the UI keeps changing the original.</summary>
    public LocalState Clone() => new()
    {
        Environment = Environment,
        Current = Current.ToDictionary(p => p.Key, p => new Dictionary<string, string>(p.Value, StringComparer.Ordinal), StringComparer.Ordinal),
        Tabs = new List<string>(Tabs),
        ActiveTab = ActiveTab,
    };

    public static LocalState Load(string dir)
    {
        var file = Path.Combine(dir, FileName);
        var s = new LocalState();
        if (!File.Exists(file)) return s;
        PimlObject root;
        try { root = Piml.Piml.Parse(File.ReadAllText(file)); }
        catch (PimlException) { return s; }
        s.Environment = PimlMap.Str(root, "environment");
        s.ActiveTab = PimlMap.Str(root, "active_tab");
        s.Tabs = PimlMap.Strings(root, "tabs").ToList();
        foreach (var scope in PimlMap.Items(root, "current"))
        {
            var id = PimlMap.Str(scope, "scope");
            if (id is null) continue;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in PimlMap.Rows(scope, "values")) values[row.Key] = row.Value;
            s.Current[id] = values;
        }
        return s;
    }

    public void Save(string dir)
    {
        var root = new PimlObject();
        if (Environment is not null) root.Add("environment", new PimlString(Environment));
        if (ActiveTab is not null) root.Add("active_tab", new PimlString(ActiveTab));
        if (Tabs.Count > 0)
        {
            var arr = new PimlArray();
            foreach (var t in Tabs) arr.Add(new PimlString(t));
            root.Add("tabs", arr);
        }
        if (Current.Count > 0)
        {
            var arr = new PimlArray();
            foreach (var (scope, values) in Current)
                arr.Add(new PimlObject
                {
                    { "scope", new PimlString(scope) },
                    { "values", PimlMap.RowsToPiml(values.Select(kv => new Model.KeyValueRow(kv.Key, kv.Value))) },
                });
            root.Add("current", arr);
        }
        AtomicFile.WriteAllText(Path.Combine(dir, FileName), Piml.Piml.Write(root));
    }
}
