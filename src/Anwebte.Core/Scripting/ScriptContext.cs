using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Scripting;

/// <summary>A variable a script set (Value) or unset (Value null), with where it happened.</summary>
public sealed record VariableChange(VariableScope Scope, string Key, string? Value, string Script, int Line);

/// <summary>A WebSocket, Socket.IO or SSE message a script handles (pm.message).</summary>
public sealed record SocketMessage(string Data, string Type, string Direction, string? Event);

/// <summary>One test result: from pm.test, tests[...], an assertion row or a snapshot.</summary>
public sealed record TestResult(string Name, bool Passed, string? Error, string Source, bool Skipped = false);

/// <summary>What a script can see and change during one send. The send pipeline fills it; scripts change it.</summary>
public sealed class ScriptContext
{
    /// <summary>"prerequest" or "test". Only pre-request scripts may change <see cref="Request"/> or skip it.</summary>
    public string EventName { get; set; } = "prerequest";
    public string RequestName { get; set; } = "";
    public string RequestId { get; set; } = "";
    public string? EnvironmentName { get; set; }
    public int Iteration { get; set; }
    public int IterationCount { get; set; } = 1;
    public IReadOnlyDictionary<string, string> IterationData { get; set; } = new Dictionary<string, string>();

    /// <summary>The request as it will be sent (unresolved {{templates}} included); pre-request scripts change this copy.</summary>
    public RequestSpec Request { get; set; } = new();
    public ResponseResult? Response { get; set; }
    public VariableScopes Scopes { get; set; } = new();

    public List<VariableChange> Changes { get; } = new();
    public List<TestResult> Tests { get; } = new();

    public bool SkipRequest { get; set; }
    /// <summary>Set by setNextRequest; null with <see cref="NextRequestSet"/> means "stop the run".</summary>
    public string? NextRequest { get; set; }
    public bool NextRequestSet { get; set; }

    /// <summary>Sends a request for pm.sendRequest through the app's engine (network profile, cookies). Null: not available.</summary>
    public Func<RequestSpec, CancellationToken, Task<ResponseResult>>? SendRequest { get; set; }

    /// <summary>The message an "on message" script runs for (streaming requests), or null.</summary>
    public SocketMessage? Message { get; set; }
    /// <summary>pm.socket.send for streaming requests, or null.</summary>
    public Func<string, Task>? SocketSend { get; set; }
    /// <summary>pm.socket.close for streaming requests, or null.</summary>
    public Action? SocketClose { get; set; }

    /// <summary>The workspace cookie jar for pm.cookies (null: no cookies).</summary>
    public State.CookieJar? Cookies { get; set; }

    /// <summary>pm.visualizer.set: a Handlebars template and its data as JSON (rendered from phase 4).</summary>
    public string? VisualizerTemplate { get; set; }
    public string? VisualizerData { get; set; }

    /// <summary>The workspace's packages folder for pm.require (null: none).</summary>
    public string? PackagesDir { get; set; }

    /// <summary>Most characters of a response body a script sees (pm.response.text()).</summary>
    public int MaxBodyChars { get; set; } = 50_000_000;
}
