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
    /// <summary>Mock servers of this workspace on this machine (a port belongs to the machine, not the API).</summary>
    public List<MockDef> Mocks { get; set; } = new();
    /// <summary>Scheduled runs of this workspace on this machine, and how each last went.</summary>
    public List<ScheduleDef> Schedules { get; set; } = new();
    public Dictionary<string, ScheduleRun> ScheduleRuns { get; set; } = new(StringComparer.Ordinal);

    /// <summary>A deep copy, for readers on another thread (a run) while the UI keeps changing the original.</summary>
    public LocalState Clone() => new()
    {
        Environment = Environment,
        Current = Current.ToDictionary(p => p.Key, p => new Dictionary<string, string>(p.Value, StringComparer.Ordinal), StringComparer.Ordinal),
        Tabs = new List<string>(Tabs),
        ActiveTab = ActiveTab,
        Mocks = new List<MockDef>(Mocks),
        Schedules = new List<ScheduleDef>(Schedules),
        ScheduleRuns = new Dictionary<string, ScheduleRun>(ScheduleRuns, StringComparer.Ordinal),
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
        foreach (var d in PimlMap.Items(root, "schedules"))
            if (PimlMap.Str(d, "name") is { } sn && PimlMap.Str(d, "collection") is { } sc)
                s.Schedules.Add(new ScheduleDef(sn, sc, PimlMap.Str(d, "folder") ?? "", PimlMap.Str(d, "environment"),
                    int.TryParse(PimlMap.Str(d, "every_minutes"), out var every) ? Math.Clamp(every, 0, 525_600) : 60,
                    PimlMap.Str(d, "daily_at"), PimlMap.Str(d, "enabled") != "false"));
        foreach (var r in PimlMap.Items(root, "schedule_runs"))
            if (PimlMap.Str(r, "name") is { } rn && DateTimeOffset.TryParse(PimlMap.Str(r, "at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at))
                s.ScheduleRuns[rn] = new ScheduleRun(at, PimlMap.Str(r, "passed") == "true", PimlMap.Str(r, "summary") ?? "");
        foreach (var m in PimlMap.Items(root, "mocks"))
            if (PimlMap.Str(m, "name") is { } name && PimlMap.Str(m, "collection") is { } coll && int.TryParse(PimlMap.Str(m, "port"), out var port) && port is > 0 and < 65536)
                s.Mocks.Add(new MockDef(name, coll, port, int.TryParse(PimlMap.Str(m, "delay_ms"), out var d) ? Math.Clamp(d, 0, 600_000) : 0, PimlMap.Str(m, "public") == "true"));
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
        if (Schedules.Count > 0)
        {
            var arr = new PimlArray();
            foreach (var d in Schedules)
            {
                var o = new PimlObject { { "name", new PimlString(d.Name) }, { "collection", new PimlString(d.Collection) } };
                if (d.Folder.Length > 0) o.Add("folder", new PimlString(d.Folder));
                if (d.Environment is { Length: > 0 } env) o.Add("environment", new PimlString(env));
                o.Add("every_minutes", new PimlString(d.EveryMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (d.DailyAt is { Length: > 0 } daily) o.Add("daily_at", new PimlString(daily));
                o.Add("enabled", new PimlString(d.Enabled ? "true" : "false"));
                arr.Add(o);
            }
            root.Add("schedules", arr);
        }
        if (ScheduleRuns.Count > 0)
        {
            var arr = new PimlArray();
            foreach (var (name, r) in ScheduleRuns)
                arr.Add(new PimlObject
                {
                    { "name", new PimlString(name) }, { "at", new PimlString(r.At.ToString("O", System.Globalization.CultureInfo.InvariantCulture)) },
                    { "passed", new PimlString(r.Passed ? "true" : "false") }, { "summary", new PimlString(r.Summary) },
                });
            root.Add("schedule_runs", arr);
        }
        if (Mocks.Count > 0)
        {
            var arr = new PimlArray();
            foreach (var m in Mocks)
                arr.Add(new PimlObject
                {
                    { "name", new PimlString(m.Name) }, { "collection", new PimlString(m.Collection) },
                    { "port", new PimlString(m.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                    { "delay_ms", new PimlString(m.DelayMs.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                    { "public", new PimlString(m.Public ? "true" : "false") },
                });
            root.Add("mocks", arr);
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

/// <summary>A mock server: the collection whose saved examples it answers with, on a local port.</summary>
/// <param name="Public">Reachable from other machines (binds 0.0.0.0) rather than this one only.</param>
public sealed record MockDef(string Name, string Collection, int Port, int DelayMs = 0, bool Public = false);
