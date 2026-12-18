using System.Reflection;
using Anwebte.Core.Scripting;
using Jint;
using Jint.Native;
using Jint.Runtime;

namespace Anwebte.Scripting;

/// <summary>
/// Runs scripts in Jint with no CLR access, a fresh engine per script, and one wall-clock limit that covers the
/// script and everything it schedules (timers, promises, requests).
/// </summary>
public sealed class JintScriptEngine(ScriptLimits limits) : IScriptEngine
{
    public JintScriptEngine() : this(ScriptLimits.Default) { }

    static readonly Lazy<Prepared<Acornima.Ast.Script>> ConsoleJs = new(() => Engine.PrepareScript(Resource("console.js"), "anwebte:console"));
    static readonly Lazy<Prepared<Acornima.Ast.Script>> PmJs = new(() => Engine.PrepareScript(Resource("pm.js"), "anwebte:pm"));
    static readonly Lazy<Prepared<Acornima.Ast.Script>> ShimsJs = new(() => Engine.PrepareScript(Resource("shims.js"), "anwebte:shims"));

    internal static string Resource(string name)
    {
        var asm = typeof(JintScriptEngine).Assembly;
        var full = asm.GetManifestResourceNames().Single(n => n.EndsWith(".Js." + name, StringComparison.Ordinal));
        using var s = asm.GetManifestResourceStream(full)!;
        return new StreamReader(s).ReadToEnd();
    }

    public async Task<ScriptOutcome> RunAsync(ScriptRun run, ScriptContext context, CancellationToken ct)
    {
        var console = new List<ConsoleEntry>();
        void Log(string level, string text) { lock (console) console.Add(new ConsoleEntry(DateTimeOffset.Now, level, text, run.Name)); }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(limits.Timeout);
        var engine = new Engine(o => o
            .LimitMemory(limits.MemoryBytes)
            .MaxStatements(limits.MaxStatements)
            .LimitRecursion(limits.MaxRecursion)
            .CancellationToken(limit.Token)
            .Strict(false));
        var loop = new EventLoop(engine);

        try
        {
            engine.SetValue("__console", new Action<string, string>(Log));
            engine.Execute(ConsoleJs.Value);
            engine.SetValue("__timer", new Func<JsValue, double, JsValue, bool, int>((f, ms, args, repeat) => loop.SetTimer(f, ms, Items(args), repeat)));
            engine.SetValue("__clearTimer", new Action<JsValue>(id => { if (id.IsNumber()) loop.ClearTimer((int)id.AsNumber()); }));
            engine.Execute("""
                var setTimeout = function (f, ms, ...a) { return __timer(f, +ms || 0, a, false); };
                var setInterval = function (f, ms, ...a) { return __timer(f, +ms || 0, a, true); };
                var setImmediate = function (f, ...a) { return __timer(f, 0, a, false); };
                var clearTimeout = __clearTimer, clearInterval = __clearTimer, clearImmediate = __clearTimer;
                """, "anwebte:timers");

            var libraries = new Libraries();
            var bridge = new PmBridge(engine, run, context, libraries);
            bridge.Install();
            engine.Execute(PmJs.Value);
            new ShimHost(engine, context).Install();
            engine.SetValue("__lib", new Func<string, JsValue>(name => libraries.Require(engine, name)));
            engine.Execute(ShimsJs.Value);

            try
            {
                engine.Execute(run.Source, run.Name);
                await loop.RunAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Jint.Runtime.JavaScriptException)
            {
                // A script error still keeps the tests and request changes made before it (as Postman does).
                Finish(engine, bridge);
                throw;
            }
            Finish(engine, bridge);
            return new ScriptOutcome(true, null, null, Snapshot());
        }
        catch (Exception e)
        {
            var (message, line) = Describe(e, run, ct, limit.Token);
            Log("error", message);
            return new ScriptOutcome(false, message, line, Snapshot());
        }

        IReadOnlyList<ConsoleEntry> Snapshot() { lock (console) return console.ToList(); }
    }

    static void Finish(Engine engine, PmBridge bridge)
    {
        var state = engine.Invoke("__pm_finish");
        if (state.IsString()) bridge.Apply(state.AsString());
    }

    static JsValue[] Items(JsValue array)
    {
        if (array is not Jint.Native.JsArray a) return [];
        var items = new JsValue[(int)a.Length];
        for (var i = 0; i < items.Length; i++) items[i] = a[(uint)i];
        return items;
    }

    (string Message, int? Line) Describe(Exception e, ScriptRun run, CancellationToken outer, CancellationToken limit)
    {
        var seconds = limits.Timeout.TotalSeconds;
        switch (e)
        {
            case OperationCanceledException or ExecutionCanceledException when outer.IsCancellationRequested:
                return ($"{run.Name}: cancelled.", null);
            case OperationCanceledException or ExecutionCanceledException or TimeoutException:
                return ($"{run.Name}: stopped because it ran longer than {seconds:0.#} s (its timers and requests included).", null);
            case StatementsCountOverflowException:
                return ($"{run.Name}: stopped because it ran longer than {limits.MaxStatements:N0} statements.", null);
            case RecursionDepthOverflowException:
                return ($"{run.Name}: stopped because its calls nested too deep (over {limits.MaxRecursion}).", null);
            case MemoryLimitExceededException:
                return ($"{run.Name}: stopped because it used too much memory (over {limits.MemoryBytes / (1024 * 1024)} MB).", null);
            case JavaScriptException js:
                return ($"{run.Name}, line {js.Location.Start.Line}: {js.Error}", js.Location.Start.Line > 0 ? js.Location.Start.Line : null);
            case Acornima.ParseErrorException pe:
                return ($"{run.Name}, line {pe.LineNumber}: syntax error: {pe.Description}", pe.LineNumber);
            default:
                return ($"{run.Name}: {e.Message}", null);
        }
    }
}
