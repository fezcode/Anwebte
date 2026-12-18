using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Anwebte.Protocols;

/// <summary>How to reach a Socket.IO server: its URL (the path is the namespace), headers, the HTTP handler, events to show (all when empty).</summary>
public sealed record SocketIoOptions(
    Uri Url, IReadOnlyList<KeyValuePair<string, string>> Headers, HttpMessageInvoker? Invoker, IReadOnlyList<string> Events, int MaxMessages = 10_000);

/// <summary>
/// A Socket.IO v5 client over Engine.IO v4, WebSocket transport only (no long-polling): namespace connect, events,
/// acknowledgements, and answering the server's pings. <see cref="Log"/> shows decoded events, not the raw frames.
/// </summary>
public sealed class SocketIoSession : IStreamSession
{
    readonly WebSocketSession _raw;
    readonly SocketIoOptions _options;
    readonly string _ns;
    readonly Dictionary<int, TaskCompletionSource<string>> _acks = new();
    readonly TaskCompletionSource<(int Interval, int Timeout)> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource<string?> _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource _closedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Timer? _watchdog;
    int _nextAck;
    int _closed;
    int _pingWindowMs;

    SocketIoSession(WebSocketSession raw, SocketIoOptions options, string ns)
    {
        _raw = raw;
        _options = options;
        _ns = ns;
        Log = new MessageLog(options.MaxMessages);
    }

    public MessageLog Log { get; }
    public bool IsOpen => Volatile.Read(ref _closed) == 0 && _raw.IsOpen;
    public Task Completion => _closedTcs.Task;
    string NsPrefix => _ns == "/" ? "" : _ns + ",";

    public static async Task<SocketIoSession> ConnectAsync(SocketIoOptions options, CancellationToken ct)
    {
        var url = options.Url;
        var ns = url.AbsolutePath.TrimEnd('/') is { Length: > 0 } p ? p : "/";
        var scheme = url.Scheme is "https" or "wss" ? "wss" : "ws";
        var query = url.Query.TrimStart('?');
        var engine = new UriBuilder(url) { Scheme = scheme, Port = url.IsDefaultPort ? -1 : url.Port, Path = "/socket.io/",
            Query = "EIO=4&transport=websocket" + (query.Length > 0 ? "&" + query : "") }.Uri;
        var raw = await WebSocketSession.ConnectAsync(new WebSocketConnectOptions(engine, options.Headers, [], options.Invoker, 200), ct).ConfigureAwait(false);
        var session = new SocketIoSession(raw, options, ns);
        raw.Log.Added += session.OnRaw;
        foreach (var m in raw.Log.Snapshot()) session.OnRaw(m);
        _ = raw.Completion.ContinueWith(_ => session.Closed(raw.Log.Snapshot().LastOrDefault(m => m.Type == "close")?.Data ?? "Closed"), TaskScheduler.Default);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var (interval, pingTimeout) = await session._opened.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            session._pingWindowMs = interval + pingTimeout;
            await raw.SendTextAsync("40" + (ns == "/" ? "" : ns + ",")).ConfigureAwait(false);
            var error = await session._connected.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            if (error is not null) throw new ProtocolException($"The server refused the namespace {ns}: {error}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await raw.DisposeAsync().ConfigureAwait(false);
            throw new ProtocolException($"{url} did not answer as a Socket.IO server (Engine.IO v4 over WebSocket).");
        }
        catch (ProtocolException)
        {
            await raw.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        session.Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "open", $"Connected to {url} · namespace {ns}", 0));
        session.ResetWatchdog();
        return session;
    }

    void ResetWatchdog()
    {
        if (_pingWindowMs <= 0) return;
        _watchdog ??= new Timer(_ => { Closed("Closed: ping timeout (the server stopped pinging)"); _ = _raw.CloseAsync(); });
        _watchdog.Change(_pingWindowMs + 200, Timeout.Infinite);
    }

    void OnRaw(ProtocolMessage m)
    {
        if (m.Direction != "in" || m.Type != "text" || m.Data.Length == 0) return;
        // A packet the client cannot read is shown and skipped; it never ends the connection.
        try { OnPacket(m.Data); }
        catch (Exception e) when (e is JsonException or FormatException or OverflowException or InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "error", $"Skipped a packet that could not be read ({e.Message}): {(m.Data.Length > 200 ? m.Data[..200] + "…" : m.Data)}", 0));
        }
    }

    void OnPacket(string data)
    {
        switch (data[0])
        {
            case '0':
                try
                {
                    var o = JsonNode.Parse(data[1..]);
                    _opened.TrySetResult(((int?)o?["pingInterval"] ?? 25000, (int?)o?["pingTimeout"] ?? 20000));
                }
                catch (JsonException) { _opened.TrySetResult((25000, 20000)); }
                break;
            case '1':
                Closed("Closed by the server");
                break;
            case '2':
                ResetWatchdog();
                _ = SendRawSafe("3");
                break;
            case '4':
                if (data.Length > 1) OnSocketPacket(data[1], data[2..]);
                break;
        }
    }

    void OnSocketPacket(char type, string rest)
    {
        // [/namespace,][ack id][JSON]
        var ns = "/";
        if (rest.StartsWith('/'))
        {
            var comma = rest.IndexOf(',');
            ns = comma < 0 ? rest : rest[..comma];
            rest = comma < 0 ? "" : rest[(comma + 1)..];
        }
        if (ns != _ns) return;
        var digits = 0;
        while (digits < rest.Length && char.IsAsciiDigit(rest[digits])) digits++;
        int? id = digits > 0 ? int.Parse(rest[..digits], CultureInfo.InvariantCulture) : null;
        var payload = rest[digits..];
        switch (type)
        {
            case '0': _connected.TrySetResult(null); break;
            case '4':
                string? message = null;
                try { message = (string?)JsonNode.Parse(payload)?["message"]; } catch (JsonException) { }
                _connected.TrySetResult(message ?? payload);
                break;
            case '1': Closed("Disconnected by the server"); break;
            case '2':
                if (JsonNode.Parse(payload) is not JsonArray { Count: > 0 } arr || (string?)arr[0] is not { } name) return;
                if (_options.Events.Count > 0 && !_options.Events.Contains(name)) return;
                var args = new JsonArray(arr.Skip(1).Select(n => n?.DeepClone()).ToArray()).ToJsonString();
                Log.Add(new ProtocolMessage(DateTimeOffset.Now, "in", "event", args, Encoding.UTF8.GetByteCount(payload), Event: name));
                break;
            case '3':
                if (id is { } ackId)
                {
                    TaskCompletionSource<string>? tcs;
                    lock (_acks) _acks.Remove(ackId, out tcs);
                    Log.Add(new ProtocolMessage(DateTimeOffset.Now, "in", "ack", payload, Encoding.UTF8.GetByteCount(payload), Event: "ack " + ackId));
                    tcs?.TrySetResult(payload);
                }
                break;
        }
    }

    async Task SendRawSafe(string text)
    {
        try { await _raw.SendTextAsync(text).ConfigureAwait(false); } catch (ProtocolException) { }
    }

    /// <summary>The args as Socket.IO sends them: a JSON array spreads into arguments, other JSON is one argument, anything else a string.</summary>
    static JsonArray Args(string text)
    {
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(text); } catch (JsonException) { parsed = JsonValue.Create(text); }
        return parsed is JsonArray a ? a : new JsonArray(parsed);
    }

    public Task EmitAsync(string eventName, string args) => Emit(eventName, args, null);

    /// <summary>Emits and waits for the server's acknowledgement; returns its arguments as a JSON array.</summary>
    public async Task<string> EmitWithAckAsync(string eventName, string args, TimeSpan timeout)
    {
        var id = Interlocked.Increment(ref _nextAck);
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_acks) _acks[id] = tcs;
        await Emit(eventName, args, id).ConfigureAwait(false);
        try { return await tcs.Task.WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException) { lock (_acks) _acks.Remove(id); throw new ProtocolException($"No acknowledgement for \"{eventName}\" within {timeout.TotalSeconds:0.#} s."); }
    }

    async Task Emit(string eventName, string args, int? ackId)
    {
        if (!IsOpen) throw new ProtocolException("The connection is closed.");
        var list = Args(args);
        var packet = new JsonArray(new JsonNode?[] { JsonValue.Create(eventName) }.Concat(list.Select(n => n?.DeepClone())).ToArray());
        await _raw.SendTextAsync("42" + NsPrefix + (ackId?.ToString(CultureInfo.InvariantCulture) ?? "") + packet.ToJsonString()).ConfigureAwait(false);
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "out", "event", list.ToJsonString(), Encoding.UTF8.GetByteCount(args), Event: eventName));
    }

    Task IStreamSession.SendAsync(string data, string? eventName) => EmitAsync(eventName is { Length: > 0 } e ? e : "message", data);

    void Closed(string why)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        _watchdog?.Dispose();
        lock (_acks) { foreach (var t in _acks.Values) t.TrySetException(new ProtocolException("The connection closed.")); _acks.Clear(); }
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "close", why, 0));
        _closedTcs.TrySetResult();
    }

    public async Task CloseAsync()
    {
        if (_raw.IsOpen) await SendRawSafe("41" + NsPrefix).ConfigureAwait(false);
        await _raw.CloseAsync().ConfigureAwait(false);
        Closed("Closed");
    }

    public async ValueTask DisposeAsync()
    {
        if (_raw.IsOpen) await CloseAsync().ConfigureAwait(false);
        _watchdog?.Dispose();
        await _raw.DisposeAsync().ConfigureAwait(false);
    }
}
