using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Run;

/// <summary>The variables a send starts from, and (for the runner) its data row.</summary>
public sealed record SendOptions(VariableScopes Scopes, EnvironmentDef? Environment = null,
    IReadOnlyDictionary<string, string>? IterationData = null, int Iteration = 0, int IterationCount = 1);

/// <summary>Everything one send produced.</summary>
public sealed record SendOutcome(
    ResponseResult Response, RequestSpec Sent, IReadOnlyList<TestResult> Tests, IReadOnlyList<ConsoleEntry> Console,
    IReadOnlyList<VariableChange> Changes, IReadOnlyList<TracedUse> Uses, bool Skipped, string? NextRequest, bool NextRequestSet,
    VariableScopes Scopes)
{
    /// <summary>The HTML a script made with pm.visualizer.set (null when none).</summary>
    public string? Visualization { get; init; }
}

/// <summary>
/// One send, Postman's way: pre-request scripts (collection, folders, request), the request, test scripts in the same
/// order, then assertions and captures. Scripts change a copy of the request; variable changes are returned for the
/// caller to persist (see <see cref="VariablePersistence"/>).
/// </summary>
public sealed class SendPipeline(IScriptEngine scripts, HttpEngine engine, SecretVault vault, CookieJar cookies, string workspaceRoot,
    Func<RequestItem, Snapshot?>? snapshots = null, IGrpcSender? grpc = null, ContractCheck? contracts = null)
{
    public async Task<SendOutcome> RunAsync(RequestItem item, RequestSpec editing, SendOptions options, CancellationToken ct)
    {
        var scopes = options.Scopes;
        if (options.IterationData is { } row)
            foreach (var (k, v) in row) scopes.Data[k] = v;
        var console = new List<ConsoleEntry>();
        List<TracedUse> uses = [];
        var ctx = new ScriptContext
        {
            EventName = "prerequest",
            RequestName = item.Name,
            RequestId = item.RelativePath,
            EnvironmentName = options.Environment?.Name,
            Iteration = options.Iteration,
            IterationCount = options.IterationCount,
            IterationData = options.IterationData ?? new Dictionary<string, string>(),
            Request = editing.Clone(),
            Scopes = scopes,
            Cookies = cookies,
            PackagesDir = Path.Combine(workspaceRoot, "packages"),
            SendRequest = SendForScriptAsync,
        };

        // Collection first, then folders down to the request (Postman's order).
        var owners = item.Ancestors().Reverse().Select(f => (Label: (f is CollectionItem ? "Collection " : "Folder ") + f.Name, f.Scripts))
            .Append(("Request " + item.Name, editing.Scripts)).ToList();

        foreach (var (label, set) in owners)
        {
            if (string.IsNullOrWhiteSpace(set.Pre)) continue;
            await RunScript(label + " / pre-request", set.Pre).ConfigureAwait(false);
            if (ctx.SkipRequest) break;
        }

        if (ctx.SkipRequest)
        {
            var skipped = new ResponseResult
            {
                ErrorKind = ErrorKind.Other, ErrorMessage = "Not sent: a pre-request script called pm.execution.skipRequest().",
                Method = ctx.Request.Method, ResolvedUrl = ctx.Request.Url,
            };
            return Outcome(skipped, skipped: true);
        }

        // The variables as the request uses them now (after the pre-request scripts), for the trace.
        uses = VariableTrace.Scan(ctx.Request, AuthResolver.Effective(item, ctx.Request.Auth).Auth, scopes);
        var response = await SendAsync(item, ctx.Request, scopes, ct).ConfigureAwait(false);
        ctx.Response = response;
        ctx.EventName = "test";
        foreach (var (label, set) in owners)
        {
            if (string.IsNullOrWhiteSpace(set.Test)) continue;
            await RunScript(label + " / test", set.Test).ConfigureAwait(false);
        }

        // Assertions and captures (no code), after the scripts, against the response as sent.
        var checks = editing.Assertions.Where(a => a.Enabled).ToList();
        var captures = editing.Captures.Where(c => c.Enabled).ToList();
        if (!response.IsError && (checks.Count > 0 || captures.Count > 0))
        {
            var body = response.Body is { IsBinary: false } rb ? rb.ReadText(ctx.MaxBodyChars) : "";
            var results = new TestResult?[checks.Count];
            for (var i = 0; i < checks.Count; i++)
                if (checks[i].Source != AssertionSource.Schema) results[i] = AssertionEvaluator.Evaluate(checks[i], response, body);
            var schemas = Enumerable.Range(0, checks.Count).Where(i => checks[i].Source == AssertionSource.Schema).ToList();
            if (schemas.Count > 0)
            {
                // Schema rows use ajv, which lives in the script engine: one generated script checks them all.
                var source = string.Join("\n", schemas.Select(i =>
                    $"pm.test({System.Text.Json.JsonSerializer.Serialize("__schema_" + i)}, () => pm.response.to.have.jsonSchema(JSON.parse({System.Text.Json.JsonSerializer.Serialize(checks[i].Expected)})));"));
                var before = ctx.Tests.Count;
                var o = await scripts.RunAsync(new ScriptRun(AssertionEvaluator.SourceName, source), ctx, ct).ConfigureAwait(false);
                var produced = ctx.Tests.Skip(before).ToList();
                ctx.Tests.RemoveRange(before, produced.Count);
                foreach (var i in schemas)
                {
                    var t = produced.FirstOrDefault(p => p.Name == "__schema_" + i);
                    results[i] = new TestResult(AssertionEvaluator.Name(checks[i]), t?.Passed ?? false,
                        t is null ? (o.Error ?? "the schema could not be checked") : t.Error, AssertionEvaluator.SourceName);
                }
                if (!o.Ok) console.AddRange(o.Console);
            }
            ctx.Tests.AddRange(results.OfType<TestResult>());

            var (changes, captureConsole) = CaptureRunner.Run(captures, response, scopes, body);
            ctx.Changes.AddRange(changes);
            console.AddRange(captureConsole);
        }

        // Contract: a request generated from a linked OpenAPI file is checked against its documented response.
        if (contracts is not null && !response.IsError && contracts.For(item, response) is { } contract)
        {
            if (contract.Failure is not null || contract.Schema is null)
                ctx.Tests.Add(new TestResult(contract.Name, contract.Failure is null, contract.Failure, "contract"));
            else
            {
                var source = $"pm.test(\"__contract\", () => pm.response.to.have.jsonSchema(JSON.parse({System.Text.Json.JsonSerializer.Serialize(contract.Schema)})));";
                var before = ctx.Tests.Count;
                var o = await scripts.RunAsync(new ScriptRun("contract", source), ctx, ct).ConfigureAwait(false);
                var produced = ctx.Tests.Skip(before).ToList();
                ctx.Tests.RemoveRange(before, produced.Count);
                var t = produced.FirstOrDefault(p => p.Name == "__contract");
                ctx.Tests.Add(new TestResult(contract.Name, t?.Passed ?? false, t is null ? (o.Error ?? "the contract could not be checked") : t.Error, "contract"));
            }
        }

        // An approved snapshot is one more check, after everything else.
        if (!response.IsError && snapshots?.Invoke(item) is { } snap)
            ctx.Tests.Add(SnapshotCheck.Evaluate(snap, response));
        return Outcome(response, skipped: false);

        async Task RunScript(string name, string source)
        {
            ct.ThrowIfCancellationRequested();
            var o = await scripts.RunAsync(new ScriptRun(name, source), ctx, ct).ConfigureAwait(false);
            console.AddRange(o.Console);
            if (!o.Ok && o.Error is not null && !ct.IsCancellationRequested)
                ctx.Tests.Add(new TestResult("Script error: " + name, false, o.Error, name));
            ct.ThrowIfCancellationRequested();
        }

        SendOutcome Outcome(ResponseResult r, bool skipped) => new(r, ctx.Request, ctx.Tests.ToList(), console, ctx.Changes.ToList(), uses,
            skipped, ctx.NextRequest, ctx.NextRequestSet, scopes) { Visualization = ctx.VisualizerTemplate };
    }

    async Task<ResponseResult> SendAsync(RequestItem item, RequestSpec spec, VariableScopes scopes, CancellationToken ct)
    {
        if (spec.Kind == RequestKinds.Grpc)
            return grpc is not null ? await grpc.SendAsync(item, spec, scopes, ct).ConfigureAwait(false)
                : new ResponseResult { ErrorKind = ErrorKind.Other, ErrorMessage = "gRPC requests cannot be sent here.", Method = "gRPC", ResolvedUrl = spec.Url };
        var (auth, owner) = AuthResolver.Effective(item, spec.Auth);
        PreparedRequest? prepared = null;
        try
        {
            prepared = RequestPreparer.Prepare(new RequestContext(spec, auth, owner, scopes, vault, workspaceRoot));
            return await engine.SendAsync(prepared, spec.Settings, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ResponseResult { ErrorKind = ErrorKind.Other, ErrorMessage = e.Message, Method = spec.Method, ResolvedUrl = spec.Url };
        }
        finally
        {
            prepared?.Message.Dispose();
        }
    }

    /// <summary>pm.sendRequest: the request as the script built it (no variables, no inherited auth), through the same engine.</summary>
    async Task<ResponseResult> SendForScriptAsync(RequestSpec spec, CancellationToken ct)
    {
        PreparedRequest? prepared = null;
        try
        {
            prepared = RequestPreparer.Prepare(new RequestContext(spec, new AuthSpec { Type = "none" }, "", new VariableScopes(), vault, workspaceRoot));
            return await engine.SendAsync(prepared, spec.Settings, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ResponseResult { ErrorKind = ErrorKind.Other, ErrorMessage = e.Message, Method = spec.Method, ResolvedUrl = spec.Url };
        }
        finally
        {
            prepared?.Message.Dispose();
        }
    }
}
