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
    public static StreamTarget Prepare(HttpEngine engine, RequestItem item, RequestSpec spec, VariableScopes scopes, SecretVault vault, string workspaceRoot)
    {
        var http = spec.Clone();
        http.Method = "GET";
        http.Body = new RequestBody();
        var raw = VariableResolver.Resolve(http.Url, scopes).Text.Trim();
        var wsScheme = raw.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ? "wss" : raw.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ? "ws" : null;
        if (wsScheme is not null) http.Url = (wsScheme == "wss" ? "https" : "http") + raw[wsScheme.Length..];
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
        var url = spec.Kind == RequestKinds.Sse ? target
            : new UriBuilder(target) { Scheme = target.Scheme == "https" ? "wss" : "ws", Port = target.IsDefaultPort ? -1 : target.Port }.Uri;
        var subprotocols = spec.Socket.Subprotocols.Select(p => VariableResolver.Resolve(p, scopes).Text).ToList();
        return new StreamTarget(url, headers, engine.InvokerFor(spec.Settings, target), subprotocols);
    }

    /// <summary>Opens the connection for the request's kind.</summary>
    public async Task<IStreamSession> OpenAsync(RequestSpec spec, string? lastEventId, CancellationToken ct) => spec.Kind switch
    {
        RequestKinds.Sse => await SseSession.ConnectAsync(new SseOptions(Url, Headers, Invoker, lastEventId), ct).ConfigureAwait(false),
        RequestKinds.SocketIo => await SocketIoSession.ConnectAsync(new SocketIoOptions(Url, Headers, Invoker, spec.Socket.Events), ct).ConfigureAwait(false),
        _ => await WebSocketSession.ConnectAsync(new WebSocketConnectOptions(Url, Headers, Subprotocols, Invoker), ct).ConfigureAwait(false),
    };
}
