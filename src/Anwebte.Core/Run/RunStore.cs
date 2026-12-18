namespace Anwebte.Core.Run;

public sealed record RunSummary(string Id, string Name, string? Environment, DateTimeOffset Started, int Requests, int TestsPassed, int TestsTotal, bool Passed);

/// <summary>Recent runs of a workspace, kept in local state (never in the workspace): the newest <see cref="Keep"/>.</summary>
public sealed class RunStore(string dir)
{
    public const int Keep = 50;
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
            foreach (var old in Files().Skip(Keep)) { try { File.Delete(old); } catch (IOException) { } }
            return id;
        }
    }

    IEnumerable<string> Files() => Directory.Exists(dir)
        ? Directory.GetFiles(dir, "*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
        : [];

    public IReadOnlyList<RunSummary> List()
    {
        var list = new List<RunSummary>();
        foreach (var f in Files())
        {
            try
            {
                var r = JsonReport.Read(File.ReadAllText(f));
                list.Add(new RunSummary(Path.GetFileNameWithoutExtension(f), r.Name, r.Environment, r.Started, r.Steps.Count, r.TestsPassed, r.TestsTotal, r.Passed));
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { }
        }
        return list;
    }

    public RunResult? Load(string id)
    {
        var f = Path.Combine(dir, Path.GetFileName(id) + ".json");
        return File.Exists(f) ? JsonReport.Read(File.ReadAllText(f)) : null;
    }
}
