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

    public const int MaxConsoleLines = 2000;
    public const int MaxConsoleChars = 10_000;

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
        var dropped = 0;
        // A runaway logger must not exhaust memory or the console: keep the first lines, count the rest.
        void Log(string level, string text)
        {
            if (text.Length > MaxConsoleChars) text = text[..MaxConsoleChars] + $"… ({text.Length - MaxConsoleChars:N0} more characters)";
            lock (console)
            {
                if (console.Count < MaxConsoleLines || level == "error" && console.Count < MaxConsoleLines + 50) console.Add(new ConsoleEntry(DateTimeOffset.Now, level, text, run.Name));
                else dropped++;
            }
        }
        var memoryBaseline = GC.GetTotalMemory(false);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(limits.Timeout);
        var engine = new Engine(o => o
            .LimitMemory(limits.MemoryBytes)
            .MaxStatements(limits.MaxStatements)
            .LimitRecursion(limits.MaxRecursion)
            .CancellationToken(limit.Token)
            .Strict(false));
        var loop = new EventLoop(engine, limits.MemoryBytes, memoryBaseline);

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
            var bridge = new PmBridge(engine, run, context, libraries, loop, limit.Token, Log);
            bridge.Install();
            engine.Execute(PmJs.Value);
            new ShimHost(engine, context).Install();
            engine.SetValue("__lib", new Func<string, JsValue>(name => libraries.Require(engine, name)));
            engine.Execute(ShimsJs.Value);

            (string Message, int? Line)? asyncError = null;
            try
            {
                if (Prepare(run) is { } prepared) engine.Execute(prepared);
                else
                {
                    // Top-level await or return (allowed in Postman): run the script as the body of an async function,
                    // on the same line so line numbers stay right; an error then arrives as a rejection.
                    engine.SetValue("__scriptError", new Action<JsValue>(e => asyncError ??= FromStack(e, run)));
                    engine.Execute("(async () => {" + run.Source + "\n})().then(undefined, __scriptError);", run.Name);
                }
                await loop.RunAsync(limit.Token).ConfigureAwait(false);
                if (asyncError is { } ae) throw new AsyncScriptException(ae.Message, ae.Line);
            }
            catch (Exception ex) when (ex is Jint.Runtime.JavaScriptException or AsyncScriptException)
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

        IReadOnlyList<ConsoleEntry> Snapshot()
        {
            lock (console)
            {
                var list = console.ToList();
                if (dropped > 0) list.Add(new ConsoleEntry(DateTimeOffset.Now, "warn", $"… {dropped:N0} more lines were not kept.", run.Name));
                return list;
            }
        }
    }

    sealed class AsyncScriptException(string message, int? line) : Exception(message) { public int? Line { get; } = line; }

    /// <summary>The script, parsed; null when it only parses as a function body (top-level await or return).</summary>
    static Prepared<Acornima.Ast.Script>? Prepare(ScriptRun run)
    {
        try { return Engine.PrepareScript(run.Source, run.Name); }
        catch (Exception e) when (ParseError(e) is { } pe && (pe.Description.Contains("await", StringComparison.OrdinalIgnoreCase)
                                                             || pe.Description.Contains("return", StringComparison.OrdinalIgnoreCase)))
        {
            try { Engine.PrepareScript("(async () => {" + run.Source + "\n})()", run.Name); return null; }
            catch (Exception) { throw pe; }
        }
    }

    /// <summary>PrepareScript wraps parse errors; this finds the parser's own exception.</summary>
    static Acornima.ParseErrorException? ParseError(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is Acornima.ParseErrorException pe) return pe;
        return null;
    }

    /// <summary>A rejected error's message and the line of the script it came from (from its stack).</summary>
    static (string Message, int? Line) FromStack(JsValue error, ScriptRun run)
    {
        string text, stack = "";
        if (error is Jint.Native.Object.ObjectInstance o)
        {
            var name = o.Get("name");
            var message = o.Get("message");
            text = message.IsUndefined() ? o.ToString() : $"{(name.IsString() ? name.AsString() : "Error")}: {message}";
            var s = o.Get("stack");
            if (s.IsString()) stack = s.AsString();
        }
        else text = error.ToString();
        var m = System.Text.RegularExpressions.Regex.Match(stack, System.Text.RegularExpressions.Regex.Escape(run.Name) + @":(\d+):\d+");
        int? line = m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
        return ($"{run.Name}{(line is { } l ? $", line {l}" : "")}: {text}", line);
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
            case MemoryLimitExceededException or EventLoop.RetainedMemoryException:
                return ($"{run.Name}: stopped because it used too much memory (over {limits.MemoryBytes / (1024 * 1024)} MB).", null);
            case AsyncScriptException a:
                return (a.Message, a.Line);
            case JavaScriptException js:
                return ($"{run.Name}, line {js.Location.Start.Line}: {js.Error}", js.Location.Start.Line > 0 ? js.Location.Start.Line : null);
            case var pex when ParseError(pex) is { } pe:
                return ($"{run.Name}, line {pe.LineNumber}: syntax error: {pe.Description}", pe.LineNumber);
            default:
                return ($"{run.Name}: {e.Message}", null);
        }
    }
}
