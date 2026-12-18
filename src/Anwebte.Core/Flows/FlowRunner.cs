using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Flows;

/// <summary>How far a flow run may go. A flow that loops stops at <see cref="MaxSteps"/>.</summary>
public sealed record FlowRunOptions(EnvironmentDef? Environment = null, int MaxSteps = 10_000, TimeSpan? Timeout = null, int MaxItems = 1000,
    Func<string, string>? Mask = null)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);
    public const int MaxDelayMs = 60_000;
}

/// <summary>One node run: the port it left by (null when it stopped there) and what it made.</summary>
public sealed record FlowStep(string NodeId, string Title, FlowNodeKind Kind, string? Port, string? Error, double Ms, string Detail);

public sealed class FlowResult
{
    public string Name { get; init; } = "";
    public List<FlowStep> Steps { get; } = [];
    /// <summary>The last value each Output node received, by node id.</summary>
    public Dictionary<string, JsonNode?> Outputs { get; } = new(StringComparer.Ordinal);
    /// <summary>Why the run stopped early (step limit, time limit, no start), or null.</summary>
    public string? Error { get; set; }
    public bool Cancelled { get; set; }
    public TimeSpan Elapsed { get; set; }
    public bool Passed => Error is null && !Cancelled && Steps.All(s => s.Error is null);
}

/// <summary>
/// Runs a flow depth first: each value a node sends on runs everything downstream of it before the node's next value
/// (a For each's "done" runs after every item). Expressions run in the script engine, with its limits; requests run
/// through the send pipeline with the flow's variables as local variables.
/// </summary>
public sealed class FlowRunner(SendPipeline pipeline, IScriptEngine scripts, Workspace ws, LocalState state, SecretVault vault,
    Action<VariableChange>? onChange = null)
{
    const int MaxPending = 100_000;
    const int MaxBodyChars = 5_000_000;

    public async Task<FlowResult> RunAsync(FlowDef flow, FlowRunOptions options, IProgress<FlowStep>? progress, CancellationToken ct)
    {
        var result = new FlowResult { Name = flow.Name };
        var clock = Stopwatch.StartNew();
        var timeout = options.Timeout ?? FlowRunOptions.DefaultTimeout;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var run = new Run(this, flow, options, result, progress, limit.Token);
        try
        {
            await run.Go().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.Cancelled = true;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            result.Error = $"Stopped: the flow ran past its time limit ({timeout.TotalSeconds:0.#} s).";
        }
        result.Elapsed = clock.Elapsed;
        return result;
    }

    sealed class Run(FlowRunner owner, FlowDef flow, FlowRunOptions options, FlowResult result, IProgress<FlowStep>? progress, CancellationToken ct)
    {
        readonly Dictionary<string, JsonNode?> _vars = new(StringComparer.Ordinal);
        // Each change with the collection of the request that made it: collection variables stay in their collection.
        readonly List<(string? Collection, VariableChange Change)> _changes = [];
        readonly Dictionary<string, HashSet<string>> _reach = new(StringComparer.Ordinal);
        readonly Stack<(FlowNode Node, JsonNode? Value)> _pending = new();

        public async Task Go()
        {
            var starts = flow.Nodes.Where(n => n.Kind == FlowNodeKind.Start).ToList();
            if (starts.Count == 0) { result.Error = "The flow has no Start node."; return; }
            for (var i = starts.Count - 1; i >= 0; i--) _pending.Push((starts[i], null));
            while (_pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (result.Steps.Count >= options.MaxSteps)
                {
                    result.Error = $"Stopped after {options.MaxSteps} steps: the flow may be looping.";
                    return;
                }
                var (node, value) = _pending.Pop();
                var sw = Stopwatch.StartNew();
                var (port, output, error, detail, extra) = await Step(node, value).ConfigureAwait(false);
                var step = new FlowStep(node.Id, node.Title, node.Kind, port, error is null ? null : M(error), sw.Elapsed.TotalMilliseconds, M(detail));
                result.Steps.Add(step);
                progress?.Report(step);
                // Pushed in reverse so they run in order; the For each's "done" goes under its items.
                if (extra is { } items)
                {
                    Send(node, "done", value);
                    for (var i = items.Count - 1; i >= 0; i--) Send(node, "each", items[i]);
                }
                else if (port is not null) Send(node, port, output);
                if (_pending.Count > MaxPending)
                {
                    result.Error = $"Stopped: more than {MaxPending} values waiting to run.";
                    return;
                }
            }
        }

        /// <summary>
        /// Sends the value to every node wired to the port, in wire order, except that a node that leads back here runs
        /// last: a loop's side branches (an Output, a Set) then see each round's value before the next round starts.
        /// </summary>
        void Send(FlowNode from, string port, JsonNode? value)
        {
            var targets = flow.Edges.Where(e => e.From == from.Id && e.Port == port).Select(e => flow.Node(e.To)).OfType<FlowNode>()
                .OrderBy(t => Reaches(t.Id).Contains(from.Id) ? 1 : 0).ToList();
            for (var i = targets.Count - 1; i >= 0; i--) _pending.Push((targets[i], value?.DeepClone()));
        }

        /// <summary>Every node reachable from <paramref name="id"/> (itself included when it is on a loop).</summary>
        HashSet<string> Reaches(string id)
        {
            if (_reach.TryGetValue(id, out var known)) return known;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Stack<string>([id]);
            while (todo.Count > 0)
            {
                var at = todo.Pop();
                foreach (var e in flow.Edges)
                    if (e.From == at && seen.Add(e.To)) todo.Push(e.To);
            }
            return _reach[id] = seen;
        }

        string M(string text) => options.Mask?.Invoke(text) ?? text;

        /// <summary>A value for a step's detail: masked whole, then cut (cutting first could leave part of a secret).</summary>
        string Show(JsonNode? v)
        {
            var text = M(v?.ToJsonString(Relaxed) ?? "null");
            return text.Length > 300 ? text[..297] + "..." : text;
        }

        async Task<(string? Port, JsonNode? Output, string? Error, string Detail, List<JsonNode?>? Items)> Step(FlowNode node, JsonNode? value)
        {
            try
            {
                switch (node.Kind)
                {
                    case FlowNodeKind.Start:
                    {
                        var v = await StartValue(node.Expression).ConfigureAwait(false);
                        return ("out", v, null, Show(v), null);
                    }
                    case FlowNodeKind.Evaluate:
                    {
                        var v = await Eval(node.Expression, value).ConfigureAwait(false);
                        return ("out", v, null, Show(v), null);
                    }
                    case FlowNodeKind.If:
                    {
                        var v = await Eval(node.Expression, value).ConfigureAwait(false);
                        var yes = Truthy(v);
                        return (yes ? "true" : "false", value, null, yes ? "true" : "false", null);
                    }
                    case FlowNodeKind.ForEach:
                    {
                        var v = await Eval(node.Expression, value).ConfigureAwait(false);
                        if (v is not JsonArray arr) return (null, null, $"For each needs a list; {(node.Expression.Trim() is { Length: > 0 } e ? e : "value")} is {Kind(v)}.", "", null);
                        if (arr.Count > options.MaxItems) return (null, null, $"For each takes at most {options.MaxItems} items; this list has {arr.Count}.", "", null);
                        return ("each", null, null, $"{arr.Count} item{(arr.Count == 1 ? "" : "s")}", arr.Select(x => x?.DeepClone()).ToList());
                    }
                    case FlowNodeKind.Set:
                    {
                        if (node.Variable.Trim().Length == 0) return (null, null, "Set needs a variable name.", "", null);
                        var v = await Eval(node.Expression, value).ConfigureAwait(false);
                        _vars[node.Variable.Trim()] = v?.DeepClone();
                        return ("out", value, null, $"{node.Variable.Trim()} = {Show(v)}", null);
                    }
                    case FlowNodeKind.Delay:
                    {
                        var ms = Math.Clamp(node.DelayMs, 0, FlowRunOptions.MaxDelayMs);
                        if (ms > 0) await Task.Delay(ms, ct).ConfigureAwait(false);
                        return ("out", value, null, $"{ms} ms", null);
                    }
                    case FlowNodeKind.Output:
                        result.Outputs[node.Id] = value?.DeepClone();
                        return (null, value, null, Show(value), null);
                    case FlowNodeKind.Request:
                        return await Request(node, value).ConfigureAwait(false);
                }
                return (null, null, $"\"{node.Kind}\" nodes cannot run.", "", null);
            }
            catch (FlowException e)
            {
                return (null, null, e.Message, "", null);
            }
        }

        async Task<(string?, JsonNode?, string?, string, List<JsonNode?>?)> Request(FlowNode node, JsonNode? value)
        {
            if (string.IsNullOrWhiteSpace(node.Request) || owner._ws.Find(node.Request) is not RequestItem item)
            {
                var missing = string.IsNullOrWhiteSpace(node.Request) ? "The node has no request." : $"There is no request at \"{node.Request}\".";
                return ("fail", new JsonObject { ["error"] = missing }, missing, "", null);
            }
            var scopes = VariableScopes.Build(owner._ws, item, options.Environment, owner._state, owner._vault);
            var collection = item.Collection?.RelativePath;
            foreach (var (owner, c) in _changes)
            {
                if (c.Scope is not (VariableScope.Global or VariableScope.Environment or VariableScope.Collection)) continue;
                if (c.Scope == VariableScope.Collection && owner != collection) continue;
                var target = scopes.Of(c.Scope);
                if (c.Value is null) target.Remove(c.Key); else target[c.Key] = c.Value;
            }
            foreach (var (k, v) in _vars) scopes.Local[k] = Text(v);
            foreach (var (k, expr) in node.Inputs)
            {
                if (k.Trim().Length == 0) continue;
                try { scopes.Local[k.Trim()] = Text(await Eval(expr, value).ConfigureAwait(false)); }
                catch (FlowException e)
                {
                    var why = $"Input {k}: {e.Message}";
                    return ("fail", new JsonObject { ["error"] = M(why) }, why, "", null);
                }
            }

            var outcome = await owner._pipeline.RunAsync(item, item.Spec, new SendOptions(scopes, options.Environment), ct).ConfigureAwait(false);
            foreach (var c in outcome.Changes)
            {
                _changes.Add((collection, c));
                owner._onChange?.Invoke(c);
            }
            var r = outcome.Response;
            var headers = new JsonObject();
            foreach (var (k, v) in r.Headers) headers[k.ToLowerInvariant()] = headers[k.ToLowerInvariant()] is JsonValue prev ? prev.GetValue<string>() + ", " + v : v;
            JsonNode? body = null;
            if (r.Body is { } b)
            {
                using (b)
                {
                    if (!b.IsBinary)
                    {
                        var text = b.ReadText(MaxBodyChars);
                        try { body = text.Length > 0 ? JsonNode.Parse(text) : null; }
                        catch (JsonException) { body = text; }
                    }
                }
            }
            var failedTests = outcome.Tests.Count(t => !t.Passed && !t.Skipped);
            var response = new JsonObject
            {
                ["status"] = r.Status, ["reason"] = r.Reason, ["body"] = body,
                ["time"] = Math.Round(r.Timings.Total.TotalMilliseconds, 1), ["tests"] = new JsonObject { ["passed"] = outcome.Tests.Count(t => t.Passed), ["failed"] = failedTests },
                ["headers"] = headers,
            };
            var sent = $"{r.Method} {r.ResolvedUrl}";
            if (outcome.Skipped) { response["error"] = r.ErrorMessage; return ("fail", response, null, sent + ": skipped by a script", null); }
            if (r.ErrorMessage is { } err) { response["error"] = err; return ("fail", response, err, sent, null); }
            var ok = r.Status is < 400 && failedTests == 0;
            return (ok ? "success" : "fail", response, null, $"{sent} → {r.Status} {r.Reason}" + (failedTests > 0 ? $", {failedTests} test(s) failed" : ""), null);
        }

        async Task<JsonNode?> StartValue(string text)
        {
            if (text.Trim().Length == 0) return null;
            try { return JsonNode.Parse(text); }
            catch (JsonException) { return await Eval(text, null).ConfigureAwait(false); }
        }

        /// <summary>Runs <paramref name="expression"/> in the script engine with <c>value</c> and <c>vars</c>; an empty one is the value itself.</summary>
        async Task<JsonNode?> Eval(string expression, JsonNode? value)
        {
            if (expression.Trim().Length == 0) return value?.DeepClone();
            var scopes = new VariableScopes();
            scopes.Local["__flow_input"] = value?.ToJsonString() ?? "null";
            var vars = new JsonObject();
            foreach (var (k, v) in _vars) vars[k] = v?.DeepClone();
            scopes.Local["__flow_vars"] = vars.ToJsonString();
            // The newline before ")" keeps a trailing // comment from swallowing the rest.
            var source = "(function () { var value = JSON.parse(pm.variables.get('__flow_input')); var vars = JSON.parse(pm.variables.get('__flow_vars'));\n"
                + "var __r = (" + expression + "\n);\n"
                + "pm.variables.set('__flow_result', __r === undefined ? 'null' : JSON.stringify(__r)); })();";
            var context = new ScriptContext { EventName = "flow", RequestName = flow.Name, Scopes = scopes, PackagesDir = Path.Combine(owner._ws.Root, "packages") };
            var outcome = await owner._scripts.RunAsync(new ScriptRun("Flow " + flow.Name, source), context, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!outcome.Ok) throw new FlowException($"{OneLine(expression)}: {outcome.Error}");
            if (!scopes.Local.TryGetValue("__flow_result", out var json)) throw new FlowException($"{OneLine(expression)}: the expression gave no value.");
            try { return JsonNode.Parse(json); }
            catch (JsonException e) { throw new FlowException($"{OneLine(expression)}: {e.Message}"); }
        }
    }

    readonly SendPipeline _pipeline = pipeline;
    readonly IScriptEngine _scripts = scripts;
    readonly Workspace _ws = ws;
    readonly LocalState _state = state;
    readonly SecretVault _vault = vault;
    readonly Action<VariableChange>? _onChange = onChange;

    sealed class FlowException(string message) : Exception(message);

    static string OneLine(string expression)
    {
        var line = string.Join(' ', expression.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length > 80 ? line[..77] + "..." : line;
    }

    /// <summary>JavaScript truthiness of a JSON value.</summary>
    public static bool Truthy(JsonNode? v) => v switch
    {
        null => false,
        JsonValue j when j.TryGetValue<bool>(out var b) => b,
        JsonValue j when j.TryGetValue<string>(out var s) => s.Length > 0,
        JsonValue j when j.TryGetValue<double>(out var d) => d != 0 && !double.IsNaN(d),
        _ => true,
    };

    /// <summary>A variable's text: strings as they are, anything else as JSON.</summary>
    public static string Text(JsonNode? v) => v is JsonValue j && j.TryGetValue<string>(out var s) ? s : v?.ToJsonString() ?? "";

    static string Kind(JsonNode? v) => v switch { null => "null", JsonObject => "an object", JsonArray => "a list", _ => "a " + v.GetValueKind().ToString().ToLowerInvariant() };

    /// <summary>JSON as people read it: "+", "&amp;" and quotes left as they are, so a secret mask finds them.</summary>
    public static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
