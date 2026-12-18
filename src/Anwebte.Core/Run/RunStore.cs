using System.Text.Json;

namespace Anwebte.Core.Run;

public sealed record RunSummary(string Id, string Name, string? Environment, DateTimeOffset Started, int Requests, int TestsPassed, int TestsTotal, bool Passed);

/// <summary>
/// Recent runs of a workspace, kept in local state (never in the workspace): the newest <see cref="Keep"/>. Each run is a
/// JSON report plus a small summary file, so listing never reads whole reports.
/// </summary>
public sealed class RunStore(string dir)
{
    public const int Keep = 50;
    const string SummarySuffix = ".summary";
    readonly object _gate = new();
    long _last;

    public string Save(RunResult r)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(dir);
            // Ticks keep file names in save order, even for runs saved within the same tick.
            var ticks = Math.Max(DateTime.UtcNow.Ticks, _last + 1);
            _last = ticks;
            var id = ticks.ToString("D19", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllText(Path.Combine(dir, id + ".json"), JsonReport.Write(r));
            var summary = new RunSummary(id, r.Name, r.Environment, r.Started, r.Steps.Count, r.TestsPassed, r.TestsTotal, r.Passed);
            File.WriteAllText(Path.Combine(dir, id + SummarySuffix), JsonSerializer.Serialize(summary));
            foreach (var old in Ids().Skip(Keep))
            {
                try { File.Delete(Path.Combine(dir, old + ".json")); File.Delete(Path.Combine(dir, old + SummarySuffix)); }
                catch (IOException) { }
            }
            return id;
        }
    }

    IEnumerable<string> Ids() => Directory.Exists(dir)
        ? Directory.GetFiles(dir, "*" + SummarySuffix).Select(f => Path.GetFileName(f)[..^SummarySuffix.Length]).OrderByDescending(x => x, StringComparer.Ordinal)
        : [];

    public IReadOnlyList<RunSummary> List()
    {
        var list = new List<RunSummary>();
        foreach (var id in Ids())
        {
            try
            {
                if (JsonSerializer.Deserialize<RunSummary>(File.ReadAllText(Path.Combine(dir, id + SummarySuffix))) is { } s) list.Add(s with { Id = id });
            }
            catch (Exception e) when (e is IOException or JsonException) { }
        }
        return list;
    }

    /// <summary>Removes one saved run (its report and summary).</summary>
    public void Delete(string id)
    {
        id = Path.GetFileName(id);
        lock (_gate)
        {
            foreach (var f in new[] { Path.Combine(dir, id + ".json"), Path.Combine(dir, id + SummarySuffix) })
                if (File.Exists(f)) File.Delete(f);
        }
    }

    /// <summary>Removes every saved run.</summary>
    public void Clear()
    {
        foreach (var id in Ids().ToList()) Delete(id);
    }

    public RunResult? Load(string id)
    {
        var f = Path.Combine(dir, Path.GetFileName(id) + ".json");
        try { return File.Exists(f) ? JsonReport.Read(File.ReadAllText(f)) : null; }
        catch (JsonException) { return null; }
    }
}
