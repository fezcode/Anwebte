namespace Anwebte.Core.Model;

/// <summary>The kinds of request a file can hold. A file without a (kind) is HTTP.</summary>
public static class RequestKinds
{
    public const string Http = "http";
    public const string WebSocket = "websocket";
    public const string SocketIo = "socketio";
    public const string Sse = "sse";
    public const string Soap = "soap";
    public const string Grpc = "grpc";
    public const string Mqtt = "mqtt";

    public static readonly IReadOnlyList<string> All = [Http, WebSocket, SocketIo, Sse, Soap, Grpc, Mqtt];

    public static bool IsStreaming(string kind) => kind is WebSocket or SocketIo or Sse or Mqtt;

    /// <summary>The short tag a list shows instead of the method for non-HTTP kinds.</summary>
    public static string Tag(string kind, string method) => kind switch { WebSocket => "WS", SocketIo => "SIO", Sse => "SSE", Grpc => "gRPC", Mqtt => "MQTT", _ => method };
}

public sealed record MqttSubscription(string Topic, int Qos = 0);

/// <summary>
/// An MQTT connection: client, protocol, subscriptions, and how messages are published (saved messages carry their
/// topic in <see cref="SavedMessage.Event"/>). The user name and password are the request's Basic auth (in the vault).
/// </summary>
public sealed class MqttSpec
{
    /// <summary>Empty: a fresh id per connection.</summary>
    public string ClientId { get; set; } = "";
    /// <summary>"5" or "3.1.1".</summary>
    public string Version { get; set; } = "5";
    public bool CleanStart { get; set; } = true;
    public int KeepAliveSeconds { get; set; } = 60;
    public List<MqttSubscription> Subscriptions { get; set; } = new();
    /// <summary>QoS and retain for messages this request publishes.</summary>
    public int Qos { get; set; }
    public bool Retain { get; set; }
    public string WillTopic { get; set; } = "";
    public string WillPayload { get; set; } = "";
    public int WillQos { get; set; }
    public bool WillRetain { get; set; }

    public MqttSpec Clone() => new()
    {
        ClientId = ClientId, Version = Version, CleanStart = CleanStart, KeepAliveSeconds = KeepAliveSeconds, Subscriptions = new(Subscriptions),
        Qos = Qos, Retain = Retain, WillTopic = WillTopic, WillPayload = WillPayload, WillQos = WillQos, WillRetain = WillRetain,
    };
}

/// <summary>A gRPC request: which method, and where its types come from (server reflection or .proto files in the workspace).</summary>
public sealed class GrpcSpec
{
    /// <summary>The service's full name, e.g. shop.Catalog.</summary>
    public string Service { get; set; } = "";
    public string Method { get; set; } = "";
    /// <summary>.proto files, relative to the workspace (or absolute).</summary>
    public List<string> ProtoFiles { get; set; } = new();
    /// <summary>Folders imports resolve from, relative to the workspace (or absolute).</summary>
    public List<string> ImportDirs { get; set; } = new();
    /// <summary>Ask the server for its types (when there are no .proto files).</summary>
    public bool UseReflection { get; set; } = true;
    /// <summary>The call's deadline (0: none for the app; runs use the step timeout).</summary>
    public int DeadlineMs { get; set; }

    public GrpcSpec Clone() => new()
    {
        Service = Service, Method = Method, ProtoFiles = new(ProtoFiles), ImportDirs = new(ImportDirs), UseReflection = UseReflection, DeadlineMs = DeadlineMs,
    };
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
