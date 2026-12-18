using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Run;

/// <summary>What to run: request paths in order, iterations, data rows, pacing and failure handling.</summary>
public sealed record RunOptions(
    IReadOnlyList<string> RequestPaths, int Iterations = 1, int DelayMs = 0, bool StopOnFailure = false, bool KeepVariableValues = true,
    IReadOnlyList<IReadOnlyDictionary<string, string>>? Data = null, int StepLimit = 1000, EnvironmentDef? Environment = null);

/// <summary>One request of a run.</summary>
public sealed record RunStep(
    int Iteration, string Path, string Name, string Method, string Url, int? Status, string Reason, double Ms, long Bytes,
    IReadOnlyList<TestResult> Tests, IReadOnlyList<ConsoleEntry> Console, string? Error, bool Skipped)
{
    public bool Failed => Error is not null && !Skipped || Tests.Any(t => !t.Passed && !t.Skipped);
}

public sealed record RunResult
{
    public string Name { get; init; } = "";
    public string? Environment { get; init; }
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset Finished { get; set; }
    public int Iterations { get; init; }
    public List<RunStep> Steps { get; init; } = new();
    public bool Cancelled { get; set; }
    /// <summary>Why the run ended early (a failed test with stop-on-failure, a setNextRequest loop), or null.</summary>
    public string? StoppedReason { get; set; }

    public int TestsTotal => Steps.Sum(s => s.Tests.Count(t => !t.Skipped));
    public int TestsPassed => Steps.Sum(s => s.Tests.Count(t => t.Passed && !t.Skipped));
    public int TestsFailed => TestsTotal - TestsPassed;
    public int RequestsFailed => Steps.Count(s => s.Error is not null && !s.Skipped);
    public bool Passed => !Cancelled && TestsFailed == 0 && RequestsFailed == 0;
    public TimeSpan Duration => Finished - Started;
}

/// <summary>
/// Runs requests through the send pipeline, in order, for each iteration. Variables scripts set flow to the
/// following requests through the run; they are written to local state at the end when <see cref="RunOptions.KeepVariableValues"/>.
/// </summary>
public sealed class CollectionRunner(SendPipeline pipeline, Workspace ws, LocalState state, SecretVault vault, Action<Action>? dispatch = null,
    LocalState? persistTo = null, Action<VariableChange>? onChange = null, IStreamStepRunner? streams = null)
{
    public async Task<RunResult> RunAsync(RunOptions options, IProgress<RunStep>? progress, CancellationToken ct)
    {
        var items = options.RequestPaths.Select(p => ws.Find(p) as RequestItem ?? throw new ArgumentException($"There is no request at \"{p}\".")).ToList();
        var iterations = Math.Max(1, options.Iterations);
        var result = new RunResult
        {
            Name = items.FirstOrDefault()?.Collection?.Name ?? "Run", Environment = options.Environment?.Name,
            Started = DateTimeOffset.Now, Iterations = iterations,
        };
        var changes = new List<(RequestItem Item, VariableChange Change)>();
        var local = new Dictionary<string, string>(StringComparer.Ordinal);
        var stepsLeft = 0;

        try
        {
            for (var i = 0; i < iterations && result.StoppedReason is null; i++)
            {
                var row = options.Data is { Count: > 0 } data ? data[Math.Min(i, data.Count - 1)] : null;
                var index = 0;
                var inIteration = 0;
                while (index >= 0 && index < items.Count)
                {
                    ct.ThrowIfCancellationRequested();
                    if (inIteration >= options.StepLimit)
                    {
                        result.StoppedReason = $"Stopped after {options.StepLimit} requests in one iteration: setNextRequest may be looping.";
                        break;
                    }
                    if (stepsLeft++ > 0 && options.DelayMs > 0) await Task.Delay(options.DelayMs, ct).ConfigureAwait(false);
                    var item = items[index];
                    var scopes = ScopesFor(item, options.Environment, changes, local);
                    var sendOptions = new SendOptions(scopes, options.Environment, row, i, iterations);
                    var streaming = RequestKinds.IsStreaming(item.Spec.Kind)
                        || (item.Spec.Kind == RequestKinds.Grpc && streams is not null && await streams.TakesAsync(item, item.Spec, sendOptions, ct).ConfigureAwait(false));
                    var outcome = !streaming
                        ? await pipeline.RunAsync(item, item.Spec, sendOptions, ct).ConfigureAwait(false)
                        : streams is not null
                            ? await streams.RunAsync(item, item.Spec, sendOptions, ct).ConfigureAwait(false)
                            : new SendOutcome(new Http.ResponseResult { ErrorKind = Http.ErrorKind.Other, ErrorMessage = "Streaming requests cannot run here.", Method = RequestKinds.Tag(item.Spec.Kind, ""), ResolvedUrl = item.Spec.Url },
                                item.Spec, [], [], [], [], false, null, false, scopes);
                    foreach (var c in outcome.Changes) { changes.Add((item, c)); onChange?.Invoke(c); }
                    local = new Dictionary<string, string>(scopes.Local, StringComparer.Ordinal);
                    var r = outcome.Response;
                    var error = r.ErrorMessage;
                    // A gRPC status other than OK fails the request, with the server's detail (the body of a failed call).
                    if (error is null && !streaming && item.Spec.Kind == RequestKinds.Grpc && r.Status is int code && code != 0)
                        error = $"{r.Reason} {code}" + (r.Body?.ReadText(500) is { Length: > 0 } detail ? ": " + detail : "");
                    var step = new RunStep(i, item.RelativePath, item.Name, r.Method, r.ResolvedUrl, r.Status, r.Reason,
                        r.Timings.Total.TotalMilliseconds, r.Body?.Length ?? 0, outcome.Tests, outcome.Console,
                        outcome.Skipped ? null : error, outcome.Skipped);
                    r.Body?.Dispose();
                    result.Steps.Add(step);
                    progress?.Report(step);
                    inIteration++;

                    if (options.StopOnFailure && step.Failed)
                    {
                        result.StoppedReason = $"Stopped: {(step.Error is not null ? "the request" : "a test")} failed in \"{item.Name}\".";
                        break;
                    }
                    if (outcome.NextRequestSet)
                    {
                        if (outcome.NextRequest is null) break;
                        var next = items.FindIndex(x => x.Name == outcome.NextRequest);
                        if (next < 0) break;
                        index = next;
                    }
                    else index++;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.Cancelled = true;
        }
        result.Finished = DateTimeOffset.Now;

        if (options.KeepVariableValues && changes.Count > 0)
        {
            // In the order they happened: the last change of a variable wins.
            void Persist()
            {
                foreach (var (item, change) in changes)
                    VariablePersistence.Apply([change], ws, item, options.Environment, persistTo ?? state, vault);
            }
            if (dispatch is null) Persist(); else dispatch(Persist);
        }
        return result;
    }

    /// <summary>Stored values, then everything the run's scripts changed so far, then the run's local variables.</summary>
    VariableScopes ScopesFor(RequestItem item, EnvironmentDef? env, List<(RequestItem Item, VariableChange Change)> changes, Dictionary<string, string> local)
    {
        var scopes = VariableScopes.Build(ws, item, env, state, vault);
        foreach (var (_, c) in changes)
        {
            if (c.Scope is not (VariableScope.Global or VariableScope.Environment or VariableScope.Collection)) continue;
            var target = scopes.Of(c.Scope);
            if (c.Value is null) target.Remove(c.Key); else target[c.Key] = c.Value;
        }
        foreach (var (k, v) in local) scopes.Local[k] = v;
        return scopes;
    }
}
