namespace Anwebte.Core.Scripting;

/// <summary>One script to run; <see cref="Name"/> (e.g. "Collection Users / pre-request") labels console lines and errors.</summary>
public sealed record ScriptRun(string Name, string Source);

/// <summary>A console line from a script, or from ANWEBTE about a script (Source is the script's name).</summary>
public sealed record ConsoleEntry(DateTimeOffset At, string Level, string Text, string? Source);

public sealed record ScriptOutcome(bool Ok, string? Error, int? ErrorLine, IReadOnlyList<ConsoleEntry> Console);

/// <summary>Per-script limits. Timeout covers the whole run, including timers and pending requests.</summary>
public sealed record ScriptLimits(TimeSpan Timeout, long MemoryBytes, int MaxStatements, int MaxRecursion)
{
    public static readonly ScriptLimits Default = new(TimeSpan.FromSeconds(10), 256L * 1024 * 1024, 10_000_000, 512);
}

/// <summary>Runs Postman-style scripts. The Jint implementation lives in Anwebte.Scripting; Core only knows this contract.</summary>
public interface IScriptEngine
{
    Task<ScriptOutcome> RunAsync(ScriptRun run, ScriptContext context, CancellationToken ct);
}
