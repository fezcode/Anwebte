namespace Anwebte.Core.Model;

/// <summary>The kinds of request a file can hold. A file without a (kind) is HTTP.</summary>
public static class RequestKinds
{
    public const string Http = "http";
    public const string WebSocket = "websocket";
    public const string SocketIo = "socketio";
    public const string Sse = "sse";
    public const string Soap = "soap";

    public static readonly IReadOnlyList<string> All = [Http, WebSocket, SocketIo, Sse, Soap];

    public static bool IsStreaming(string kind) => kind is WebSocket or SocketIo or Sse;

    /// <summary>The short tag a list shows instead of the method for non-HTTP kinds.</summary>
    public static string Tag(string kind, string method) => kind switch { WebSocket => "WS", SocketIo => "SIO", Sse => "SSE", _ => method };
}

/// <summary>A message kept with a streaming request, ready to send. Type: text, binary (base64) or json; Event for Socket.IO.</summary>
public sealed record SavedMessage(string Name, string Data, string Type = "text", string? Event = null);

/// <summary>What a streaming request (WebSocket, Socket.IO, SSE) keeps besides URL and headers.</summary>
public sealed class SocketSpec
{
    public List<string> Subprotocols { get; set; } = new();
    /// <summary>Socket.IO events to listen to (all when empty).</summary>
    public List<string> Events { get; set; } = new();
    public List<SavedMessage> Messages { get; set; } = new();
    /// <summary>In runs: stop after this many received messages (0: no limit).</summary>
    public int StopAfterMessages { get; set; }
    /// <summary>In runs: stop after this long (0: the default, 10 s).</summary>
    public int TimeoutMs { get; set; }

    public SocketSpec Clone() => new()
    {
        Subprotocols = new(Subprotocols), Events = new(Events), Messages = new(Messages), StopAfterMessages = StopAfterMessages, TimeoutMs = TimeoutMs,
    };
}
