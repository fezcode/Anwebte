using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Protocols;

/// <summary>
/// Where a streaming request connects, with what: prepared like an HTTP GET to the same place, so variables, auth
/// (headers and query) and cookies apply, and the engine's handler carries proxy, CA trust and certificates.
/// </summary>
public sealed record StreamTarget(Uri Url, IReadOnlyList<KeyValuePair<string, string>> Headers, HttpMessageInvoker Invoker, IReadOnlyList<string> Subprotocols)
{
    /// <summary>The request body with variables applied (gRPC: the first request message).</summary>
    public string Body { get; init; } = "";

    public Grpc.GrpcTarget Grpc => new(Url, Headers, Invoker);

    public static StreamTarget Prepare(HttpEngine engine, RequestItem item, RequestSpec spec, VariableScopes scopes, SecretVault vault, string workspaceRoot)
    {
        var http = spec.Clone();
        http.Method = "GET";
        http.Body = new RequestBody();
        var raw = VariableResolver.Resolve(http.Url, scopes).Text.Trim();
        var wsScheme = raw.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ? "wss" : raw.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ? "ws"
            : raw.StartsWith("grpcs://", StringComparison.OrdinalIgnoreCase) ? "grpcs" : raw.StartsWith("grpc://", StringComparison.OrdinalIgnoreCase) ? "grpc" : null;
        if (wsScheme is not null) http.Url = (wsScheme is "wss" or "grpcs" ? "https" : "http") + raw[wsScheme.Length..];
        var (auth, owner) = AuthResolver.Effective(item, spec.Auth);
        using var prepared = RequestPreparer.Prepare(new RequestContext(http, auth, owner, scopes, vault, workspaceRoot)).Message;
        var target = prepared.RequestUri ?? throw new UriFormatException("The URL is not valid.");
        var headers = prepared.Headers.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
        if (spec.Settings.UseCookies && engine.CookieHeaderFor(target) is { Length: > 0 } jar)
        {
            var mine = headers.FirstOrDefault(h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)).Value;
            headers.RemoveAll(h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase));
            headers.Add(new("Cookie", mine is { Length: > 0 } ? mine + "; " + jar : jar));
        }
        var url = spec.Kind is RequestKinds.Sse or RequestKinds.Grpc ? target
            : new UriBuilder(target) { Scheme = target.Scheme == "https" ? "wss" : "ws", Port = target.IsDefaultPort ? -1 : target.Port }.Uri;
        var subprotocols = spec.Socket.Subprotocols.Select(p => VariableResolver.Resolve(p, scopes).Text).ToList();
        // A gRPC request's body is always its JSON message.
        var body = spec.Body.Mode == BodyMode.Raw || spec.Kind == RequestKinds.Grpc ? VariableResolver.Resolve(spec.Body.Raw, scopes).Text : "";
        return new StreamTarget(url, headers, engine.InvokerFor(spec.Settings, target), subprotocols) { Body = body };
    }

    /// <summary>Opens the connection for the request's kind.</summary>
    public async Task<IStreamSession> OpenAsync(RequestSpec spec, string? lastEventId, CancellationToken ct, Grpc.GrpcResolver? grpc = null, IReadOnlyList<string>? extra = null) => spec.Kind switch
    {
        RequestKinds.Grpc => await OpenGrpcAsync(spec, grpc ?? throw new ProtocolException("gRPC calls cannot be opened here."), extra ?? [], ct).ConfigureAwait(false),
        RequestKinds.Sse => await SseSession.ConnectAsync(new SseOptions(Url, Headers, Invoker, lastEventId), ct).ConfigureAwait(false),
        RequestKinds.SocketIo => await SocketIoSession.ConnectAsync(new SocketIoOptions(Url, Headers, Invoker, spec.Socket.Events), ct).ConfigureAwait(false),
        _ => await WebSocketSession.ConnectAsync(new WebSocketConnectOptions(Url, Headers, Subprotocols, Invoker), ct).ConfigureAwait(false),
    };

    /// <summary>A streaming gRPC call: the body is the first request (a server-streaming call's only one), then <paramref name="extra"/>.</summary>
    async Task<IStreamSession> OpenGrpcAsync(RequestSpec spec, Grpc.GrpcResolver grpc, IReadOnlyList<string> extra, CancellationToken ct)
    {
        var method = await grpc.MethodAsync(spec, Grpc, ct).ConfigureAwait(false);
        var first = Body.Trim().Length > 0 ? [Body] : new List<string>();
        var initial = method.ClientStreaming ? first.Concat(extra).ToList() : first.Count > 0 ? first : extra.Take(1).ToList();
        var deadline = spec.Grpc.DeadlineMs > 0 ? TimeSpan.FromMilliseconds(spec.Grpc.DeadlineMs) : (TimeSpan?)null;
        try { return await Anwebte.Protocols.Grpc.GrpcCall.StartAsync(Grpc, method, initial, deadline, ct).ConfigureAwait(false); }
        catch (Anwebte.Protocols.Grpc.ProtoException e) { throw new ProtocolException(e.Message, e); }
    }
}
