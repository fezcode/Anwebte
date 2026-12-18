using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Protocols;

namespace Anwebte.App.ViewModels;

/// <summary>
/// Runs scheduled collection runs while the app is open: a tick every 30 s starts each due schedule, one run per
/// schedule at a time (a run longer than its interval is not overlapped or queued). Results are saved with the runner's
/// history; a failure raises <see cref="Notice"/>. A schedule whose collection, folder or environment is gone is turned
/// off with a note. Nothing runs while the app is closed: the CLI covers that.
/// </summary>
public sealed class SchedulerService(WorkspaceSession session) : IDisposable
{
    readonly Dictionary<string, Task> _running = new(StringComparer.Ordinal);
    readonly object _gate = new();
    Timer? _timer;
    // Runs in flight stop with the workspace, and nothing is written after it closed.
    readonly CancellationTokenSource _shutdown = new();
    bool _disposed;

    public event Action<string>? Notice;
    public event Action? Completed;

    public bool IsRunning(string name) { lock (_gate) return _running.ContainsKey(name); }

    public void Start() => _timer ??= new Timer(_ => session.Post(() => _ = TickAsync(DateTimeOffset.Now)), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

    public Task TickAsync(DateTimeOffset now)
    {
        if (_disposed) return Task.CompletedTask;
        var started = new List<Task>();
        foreach (var def in session.State.Schedules.ToList())
        {
            if (!def.Enabled || IsRunning(def.Name)) continue;
            if (Problem(def) is { } problem)
            {
                Disable(def, now, problem);
                continue;
            }
            var last = session.State.ScheduleRuns.TryGetValue(def.Name, out var r) ? r.At : (DateTimeOffset?)null;
            if (ScheduleClock.NextDue(def, last, now, TimeZoneInfo.Local) > now) continue;
            started.Add(Begin(def, now));
        }
        return Task.WhenAll(started);
    }

    /// <summary>Runs a schedule now, whatever its time (unless it is already running).</summary>
    public Task RunNowAsync(string name)
    {
        var def = session.State.Schedules.FirstOrDefault(d => d.Name == name);
        if (def is null || IsRunning(name)) return Task.CompletedTask;
        if (Problem(def) is { } problem) { Disable(def, DateTimeOffset.Now, problem); return Task.CompletedTask; }
        return Begin(def, DateTimeOffset.Now);
    }

    string? Problem(ScheduleDef d)
    {
        var collection = session.Workspace.Collections.FirstOrDefault(c => c.Slug == d.Collection);
        if (collection is null) return $"The collection \"{d.Collection}\" no longer exists; the schedule is turned off.";
        if (d.Folder.Length > 0 && session.Workspace.Find(collection.RelativePath + "/" + d.Folder.Trim('/')) is not FolderItem)
            return $"The folder \"{d.Folder}\" no longer exists in {collection.Name}; the schedule is turned off.";
        if (d.Environment is { Length: > 0 } env && session.Workspace.Environments.All(e => e.Slug != env))
            return $"The environment \"{env}\" no longer exists; the schedule is turned off.";
        return null;
    }

    void Disable(ScheduleDef d, DateTimeOffset now, string why)
    {
        var i = session.State.Schedules.FindIndex(x => x.Name == d.Name);
        if (i >= 0) session.State.Schedules[i] = d with { Enabled = false };
        session.State.ScheduleRuns[d.Name] = new ScheduleRun(now, false, why);
        session.SaveState();
        Notice?.Invoke($"Scheduled run \"{d.Name}\": {why}");
        Completed?.Invoke();
    }

    Task Begin(ScheduleDef def, DateTimeOffset now)
    {
        var task = RunAsync(def, now);
        lock (_gate) _running[def.Name] = task;
        return task;
    }

    async Task RunAsync(ScheduleDef def, DateTimeOffset now)
    {
        try
        {
            var collection = session.Workspace.Collections.First(c => c.Slug == def.Collection);
            FolderItem start = def.Folder.Length > 0 ? (FolderItem)session.Workspace.Find(collection.RelativePath + "/" + def.Folder.Trim('/'))! : collection;
            var env = def.Environment is { Length: > 0 } e ? session.Workspace.Environments.First(x => x.Slug == e) : null;
            var paths = start.Descendants().OfType<RequestItem>().Select(r => r.RelativePath).ToList();
            var mask = SecretMask.FromVault(session.Vault);
            var pipeline = new SendPipeline(session.Scripts, session.Engine, session.Vault, session.Cookies, session.Workspace.Root,
                session.Store.LoadSnapshot, session.GrpcSender, session.Contracts);
            // A scheduled run reads a copy of the stored values and changes nothing (as a monitor would).
            var runner = new CollectionRunner(pipeline, session.Workspace, session.State.Clone(), session.Vault,
                streams: new StreamStepRunner(session.Engine, session.Scripts, session.Vault, session.Cookies, session.Workspace.Root, session.Grpc));
            var token = _shutdown.Token;
            var result = await Task.Run(() => runner.RunAsync(new RunOptions(paths, Environment: env), null, token));
            if (_disposed || result.Cancelled) return;
            var kept = mask.Mask(result);
            try { await Task.Run(() => new RunStore(Path.Combine(session.StateDir, "runs")).Save(kept)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { session.ReportError("Could not keep the scheduled run: " + ex.Message); }
            var summary = $"{result.TestsPassed} of {result.TestsTotal} tests passed · {result.Steps.Count} request{(result.Steps.Count == 1 ? "" : "s")}"
                + (result.RequestsFailed > 0 ? $" · {result.RequestsFailed} failed" : "");
            session.Post(() =>
            {
                if (_disposed) return;
                session.State.ScheduleRuns[def.Name] = new ScheduleRun(now, result.Passed, summary);
                session.SaveState();
                if (!result.Passed) Notice?.Invoke($"Scheduled run \"{def.Name}\" failed: {summary}");
            });
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception e) when (e is not OutOfMemoryException && !_disposed)
        {
            // A run that could not finish is recorded (so it waits for its next time) and reported.
            session.Post(() =>
            {
                if (_disposed) return;
                session.State.ScheduleRuns[def.Name] = new ScheduleRun(now, false, "The run failed: " + e.Message);
                session.SaveState();
                Notice?.Invoke($"Scheduled run \"{def.Name}\" failed: {e.Message}");
            });
        }
        finally
        {
            lock (_gate) _running.Remove(def.Name);
            session.Post(() => Completed?.Invoke());
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
        _shutdown.Cancel();
    }
}
