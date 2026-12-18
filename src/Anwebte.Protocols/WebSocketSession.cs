using System.Net.WebSockets;
using System.Text;
using Anwebte.Core.Http;
using Anwebte.Core.Model;

namespace Anwebte.Protocols;

/// <summary>How to open a WebSocket: URL, headers (auth and cookies included), subprotocols, and the HTTP handler to upgrade through.</summary>
public sealed record WebSocketConnectOptions(
    Uri Url, IReadOnlyList<KeyValuePair<string, string>> Headers, IReadOnlyList<string> Subprotocols, HttpMessageInvoker? Invoker,
    int MaxMessages = 10_000, int MaxMessageBytes = 1024 * 1024);

public static class SocketConnect
{
    /// <summary>Options that go through the app's engine: its proxy, CA trust, client certificate and TLS checks, and the jar's cookies.</summary>
    public static WebSocketConnectOptions For(HttpEngine engine, Uri url, IReadOnlyList<KeyValuePair<string, string>> headers, IReadOnlyList<string> subprotocols,
        RequestSettings settings, int maxMessages = 10_000)
    {
        var http = new UriBuilder(url) { Scheme = url.Scheme == "wss" ? "https" : "http", Port = url.IsDefaultPort ? -1 : url.Port }.Uri;
        var all = headers.ToList();
        if (settings.UseCookies && engine.CookieHeaderFor(http) is { Length: > 0 } cookie)
        {
            var mine = all.FirstOrDefault(h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase));
            all.RemoveAll(h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase));
            all.Add(new("Cookie", mine.Value is { Length: > 0 } v ? v + "; " + cookie : cookie));
        }
        return new WebSocketConnectOptions(url, all, subprotocols, engine.InvokerFor(settings, http), maxMessages);
    }
}

/// <summary>An open WebSocket: everything sent and received goes to <see cref="Log"/>; the receive loop runs until the connection closes.</summary>
public sealed class WebSocketSession : IStreamSession
{
    readonly ClientWebSocket _ws;
    readonly WebSocketConnectOptions _options;
    readonly CancellationTokenSource _cts = new();
    readonly SemaphoreSlim _sendGate = new(1, 1);
    int _closed;

    WebSocketSession(ClientWebSocket ws, WebSocketConnectOptions options)
    {
        _ws = ws;
        _options = options;
        Log = new MessageLog(options.MaxMessages);
    }

    public MessageLog Log { get; }
    public string? Subprotocol => _ws.SubProtocol;
    public bool IsOpen => Volatile.Read(ref _closed) == 0 && _ws.State == WebSocketState.Open;
    /// <summary>Completes when the connection has closed, whoever closed it.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    public static async Task<WebSocketSession> ConnectAsync(WebSocketConnectOptions options, CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        foreach (var p in options.Subprotocols.Where(p => p.Trim().Length > 0)) ws.Options.AddSubProtocol(p.Trim());
        foreach (var (k, v) in options.Headers)
        {
            if (k.Equals("Sec-WebSocket-Protocol", StringComparison.OrdinalIgnoreCase)) continue;
            try { ws.Options.SetRequestHeader(k, v); }
            catch (ArgumentException) { }
        }
        var session = new WebSocketSession(ws, options);
        try
        {
            if (options.Invoker is { } invoker) await ws.ConnectAsync(options.Url, invoker, ct).ConfigureAwait(false);
            else await ws.ConnectAsync(options.Url, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or HttpRequestException or IOException or InvalidOperationException)
        {
            ws.Dispose();
            var detail = e.InnerException is { } inner ? $"{e.Message} ({inner.Message})" : e.Message;
            throw new ProtocolException($"Could not connect to {options.Url}: {detail}", e);
        }
        session.Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "open",
            $"Connected to {options.Url}" + (ws.SubProtocol is { } p2 ? $" · subprotocol {p2}" : ""), 0));
        session.Completion = Task.Run(session.ReceiveLoop);
        return session;
    }

    async Task ReceiveLoop()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                message.SetLength(0);
                long total = 0;
                WebSocketReceiveResult r;
                do
                {
                    r = await _ws.ReceiveAsync(buffer, _cts.Token).ConfigureAwait(false);
                    total += r.Count;
                    // Past the size cap the rest of the message is read and dropped.
                    if (message.Length < _options.MaxMessageBytes) message.Write(buffer, 0, (int)Math.Min(r.Count, _options.MaxMessageBytes - message.Length));
                } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);

                if (r.MessageType == WebSocketMessageType.Close)
                {
                    Closed($"Closed by the server: {(int?)_ws.CloseStatus} {_ws.CloseStatusDescription}".TrimEnd());
                    if (_ws.State == WebSocketState.CloseReceived)
                        try { await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).ConfigureAwait(false); } catch (WebSocketException) { }
                    return;
                }
                var bytes = message.ToArray();
                var data = r.MessageType == WebSocketMessageType.Text ? Encoding.UTF8.GetString(bytes) : Convert.ToBase64String(bytes);
                Log.Add(new ProtocolMessage(DateTimeOffset.Now, "in", r.MessageType == WebSocketMessageType.Text ? "text" : "binary", data, total, total > bytes.Length));
            }
        }
        catch (OperationCanceledException) { Closed("Closed"); }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException)
        {
            Closed("Connection lost: " + (e.InnerException?.Message ?? e.Message));
        }
        catch (Exception e)
        {
            // Anything else (a listener that failed) still ends with a reason, and the socket is let go.
            Closed("Connection lost: " + e.Message);
            try { _ws.Abort(); } catch (ObjectDisposedException) { }
        }
    }

    void Closed(string why)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "close", why, 0));
    }

    Task IStreamSession.SendAsync(string data, string? eventName) => SendTextAsync(data);
    Task IStreamSession.CloseAsync() => CloseAsync();

    public Task SendTextAsync(string text) => SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, text);

    public Task SendBinaryAsync(byte[] data) => SendAsync(data, WebSocketMessageType.Binary, Convert.ToBase64String(data));

    async Task SendAsync(byte[] data, WebSocketMessageType type, string shown)
    {
        if (!IsOpen) throw new ProtocolException("The connection is closed.");
        await _sendGate.WaitAsync().ConfigureAwait(false);
        try { await _ws.SendAsync(data, type, true, _cts.Token).ConfigureAwait(false); }
        catch (Exception e) when (e is WebSocketException or IOException) { throw new ProtocolException("Could not send: " + e.Message, e); }
        finally { _sendGate.Release(); }
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "out", type == WebSocketMessageType.Text ? "text" : "binary", shown, data.Length));
    }

    /// <summary>Closes politely (1000); if the server does not answer within two seconds, aborts.</summary>
    public async Task CloseAsync(int code = 1000, string reason = "")
    {
        if (_ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await _ws.CloseAsync((WebSocketCloseStatus)code, reason, timeout.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException) { _ws.Abort(); }
        }
        _cts.Cancel();
        try { await Completion.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (TimeoutException) { _ws.Abort(); }
        Closed($"Closed: {code} {reason}".TrimEnd());
    }

    public async ValueTask DisposeAsync()
    {
        if (_ws.State is WebSocketState.Open or WebSocketState.CloseReceived) await CloseAsync().ConfigureAwait(false);
        _cts.Cancel();
        _ws.Dispose();
        _cts.Dispose();
    }
}
