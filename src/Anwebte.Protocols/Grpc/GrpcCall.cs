using System.Diagnostics;
using System.Text;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Grpc.Core;
using Grpc.Net.Client;

namespace Anwebte.Protocols.Grpc;

/// <summary>Where a gRPC call goes and with what: the address, metadata, and the engine's HTTP stack (proxy, CA trust, certificates).</summary>
public sealed record GrpcTarget(Uri Address, IReadOnlyList<KeyValuePair<string, string>> Metadata, HttpMessageInvoker Invoker)
{
    public static GrpcTarget For(HttpEngine engine, Uri address, IReadOnlyList<KeyValuePair<string, string>> metadata, RequestSettings settings) =>
        new(address, metadata, engine.InvokerFor(settings, address));

    /// <summary>A channel over the engine's invoker; disposing it leaves the engine's connections alone.</summary>
    internal GrpcChannel Channel() => GrpcChannel.ForAddress(Address, new GrpcChannelOptions
    {
        HttpHandler = new InvokerHandler(Invoker),
        DisposeHttpClient = true,
        MaxReceiveMessageSize = 16 * 1024 * 1024,
        MaxSendMessageSize = 16 * 1024 * 1024,
    });

    // Headers HTTP/2 or gRPC own; the rest of the request's headers become call metadata.
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "host", "content-type", "content-length", "te", "user-agent", "connection", "transfer-encoding", "accept-encoding", "grpc-timeout", "grpc-encoding", "grpc-accept-encoding",
    };

    internal Metadata Headers()
    {
        var m = new Metadata();
        foreach (var (k, v) in Metadata)
        {
            var key = k.Trim().ToLowerInvariant();
            if (key.Length == 0 || Reserved.Contains(key) || key.StartsWith(':')) continue;
            if (key.EndsWith("-bin", StringComparison.Ordinal))
            {
                try { m.Add(key, Convert.FromBase64String(v)); } catch (FormatException) { throw new ProtoException($"The metadata {k} ends in -bin, so its value is base64."); }
            }
            else m.Add(key, v);
        }
        return m;
    }

    sealed class InvokerHandler(HttpMessageInvoker inner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => inner.SendAsync(request, ct);
    }
}

public sealed record GrpcUnaryResult(int StatusCode, string StatusName, string StatusDetail,
    IReadOnlyList<KeyValuePair<string, string>> Headers, IReadOnlyList<KeyValuePair<string, string>> Trailers,
    string? Body, long Size, TimeSpan Elapsed)
{
    public bool Ok => StatusCode == 0;
}

/// <summary>Dynamic gRPC calls: JSON in, JSON out, typed by descriptors at run time.</summary>
public static class GrpcCall
{
    static readonly Marshaller<byte[]> Bytes = Marshallers.Create(b => b, b => b);

    internal static Method<byte[], byte[]> MethodOf(GrpcMethod m) => new(
        (m.ClientStreaming, m.ServerStreaming) switch
        {
            (false, false) => MethodType.Unary, (false, true) => MethodType.ServerStreaming,
            (true, false) => MethodType.ClientStreaming, _ => MethodType.DuplexStreaming,
        },
        m.Service, m.Name, Bytes, Bytes);

    /// <summary>"NotFound" as gRPC writes it: NOT_FOUND.</summary>
    public static string StatusName(StatusCode code) => code switch
    {
        StatusCode.OK => "OK",
        _ => string.Concat(code.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + c : c.ToString())).ToUpperInvariant(),
    };

    internal static List<KeyValuePair<string, string>> Pairs(Metadata? m) =>
        m?.Select(e => new KeyValuePair<string, string>(e.Key, e.IsBinary ? Convert.ToBase64String(e.ValueBytes) : e.Value)).ToList() ?? [];

    internal static string Reason(RpcException e) =>
        e.Status.DebugException is { } inner && !e.Status.Detail.Contains(inner.Message, StringComparison.Ordinal)
            ? $"{e.Status.Detail} ({Innermost(inner).Message})" : e.Status.Detail;

    static Exception Innermost(Exception e) { while (e.InnerException is { } i) e = i; return e; }

    /// <summary>
    /// One request, one response. The message is encoded first, so one that does not fit the input type throws
    /// <see cref="ProtoException"/> before anything is sent. Any gRPC status (deadline, unavailable, errors) is a result.
    /// </summary>
    public static async Task<GrpcUnaryResult> UnaryAsync(GrpcTarget target, GrpcMethod method, string json, TimeSpan? deadline, CancellationToken ct)
    {
        var request = ProtoCodec.Encode(method.Input, json);
        using var channel = target.Channel();
        var sw = Stopwatch.StartNew();
        var options = new CallOptions(target.Headers(), deadline is { } d ? DateTime.UtcNow + d : null, ct);
        using var call = channel.CreateCallInvoker().AsyncUnaryCall(MethodOf(method), null, options, request);
        List<KeyValuePair<string, string>> headers = [];
        try
        {
            try { headers = Pairs(await call.ResponseHeadersAsync.ConfigureAwait(false)); }
            catch (RpcException) { }
            var response = await call.ResponseAsync.ConfigureAwait(false);
            return new GrpcUnaryResult(0, "OK", "", headers, Pairs(call.GetTrailers()), ProtoCodec.Decode(method.Output, response), response.Length, sw.Elapsed);
        }
        catch (RpcException) when (ct.IsCancellationRequested)
        {
            // The user (or the run) cancelled: that is a cancellation, not a gRPC result.
            throw new OperationCanceledException(ct);
        }
        catch (RpcException e)
        {
            return new GrpcUnaryResult((int)e.StatusCode, StatusName(e.StatusCode), Reason(e), headers, Pairs(e.Trailers), null, 0, sw.Elapsed);
        }
    }

    /// <summary>
    /// Starts a streaming call. <paramref name="initial"/> messages are sent first; a server-streaming call sends exactly
    /// one request (the first, or <c>{}</c>). The response stream fills the session's timeline.
    /// </summary>
    public static Task<GrpcStreamSession> StartAsync(GrpcTarget target, GrpcMethod method, IReadOnlyList<string> initial, TimeSpan? deadline, CancellationToken ct)
    {
        // Encode everything first: a bad message is reported before the call starts.
        var encoded = method.ClientStreaming
            ? initial.Select(j => ProtoCodec.Encode(method.Input, j)).ToList()
            : [ProtoCodec.Encode(method.Input, initial.FirstOrDefault() ?? "{}")];
        return GrpcStreamSession.StartAsync(target, method, initial.Count > 0 ? initial : ["{}"], encoded, deadline, ct);
    }
}

/// <summary>A streaming gRPC call as a timeline: messages sent ("out") and received ("in"), then the status as the close entry.</summary>
public sealed class GrpcStreamSession : IStreamSession
{
    readonly GrpcChannel _channel;
    readonly GrpcMethod _method;
    readonly CancellationTokenSource _cts;
    readonly IClientStreamWriter<byte[]>? _writer;
    readonly IAsyncStreamReader<byte[]>? _reader;
    readonly Task<byte[]>? _single;
    readonly IDisposable _call;
    readonly Func<Metadata> _trailers;
    readonly Task<Metadata> _headers;
    readonly SemaphoreSlim _writeGate = new(1, 1);
    bool _halfClosed;
    int _closed;

    public MessageLog Log { get; } = new();
    /// <summary>The call's status once it ended (0 is OK), with the server's detail.</summary>
    public int? StatusCode { get; private set; }
    public string StatusName { get; private set; } = "";
    public string StatusDetail { get; private set; } = "";
    public bool ClientStreaming => _writer is not null;
    public bool IsOpen => Volatile.Read(ref _closed) == 0;
    public Task Completion { get; private set; } = Task.CompletedTask;

    GrpcStreamSession(GrpcChannel channel, GrpcMethod method, CancellationTokenSource cts, CallInvoker invoker, CallOptions options, byte[]? serverStreamingRequest)
    {
        _channel = channel;
        _method = method;
        _cts = cts;
        var m = GrpcCall.MethodOf(method);
        switch ((method.ClientStreaming, method.ServerStreaming))
        {
            case (false, true):
                var ss = invoker.AsyncServerStreamingCall(m, null, options, serverStreamingRequest!);
                (_reader, _call, _trailers, _headers) = (ss.ResponseStream, ss, ss.GetTrailers, ss.ResponseHeadersAsync);
                break;
            case (true, false):
                var cs = invoker.AsyncClientStreamingCall(m, null, options);
                (_writer, _single, _call, _trailers, _headers) = (cs.RequestStream, cs.ResponseAsync, cs, cs.GetTrailers, cs.ResponseHeadersAsync);
                break;
            case (true, true):
                var ds = invoker.AsyncDuplexStreamingCall(m, null, options);
                (_writer, _reader, _call, _trailers, _headers) = (ds.RequestStream, ds.ResponseStream, ds, ds.GetTrailers, ds.ResponseHeadersAsync);
                break;
            default:
                throw new ProtoException($"{method.Path} is unary: send it as a request.");
        }
    }

    internal static async Task<GrpcStreamSession> StartAsync(GrpcTarget target, GrpcMethod method, IReadOnlyList<string> json, List<byte[]> encoded,
        TimeSpan? deadline, CancellationToken ct)
    {
        var channel = target.Channel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var options = new CallOptions(target.Headers(), deadline is { } d ? DateTime.UtcNow + d : null, cts.Token);
        var session = new GrpcStreamSession(channel, method, cts, channel.CreateCallInvoker(), options, method.ClientStreaming ? null : encoded[0]);
        session.Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "open", $"Calling {method.Path} ({method.Kind}) on {target.Address}", 0));
        if (!method.ClientStreaming) session.LogOut(json[0], encoded[0].Length);
        session.Completion = Task.Run(session.ReceiveAsync);
        if (method.ClientStreaming)
            for (var i = 0; i < encoded.Count; i++) await session.WriteAsync(json[i], encoded[i]).ConfigureAwait(false);
        return session;
    }

    void LogOut(string json, long size) => Log.Add(new ProtocolMessage(DateTimeOffset.Now, "out", "message", Compact(json), size));

    static string Compact(string json)
    {
        try { return System.Text.Json.Nodes.JsonNode.Parse(json)?.ToJsonString() ?? json; } catch (System.Text.Json.JsonException) { return json; }
    }

    async Task ReceiveAsync()
    {
        try
        {
            if (_reader is not null)
            {
                while (await _reader.MoveNext(CancellationToken.None).ConfigureAwait(false)) LogIn(_reader.Current);
            }
            else if (_single is not null) LogIn(await _single.ConfigureAwait(false));
            var trailers = SafeTrailers();
            (StatusCode, StatusName) = (0, "OK");
            Closed("Closed: OK 0" + Describe(trailers));
        }
        catch (RpcException e)
        {
            (StatusCode, StatusName, StatusDetail) = ((int)e.StatusCode, GrpcCall.StatusName(e.StatusCode), GrpcCall.Reason(e));
            Closed($"Closed: {GrpcCall.StatusName(e.StatusCode)} {(int)e.StatusCode}" + (GrpcCall.Reason(e) is { Length: > 0 } r ? " · " + r : "") + Describe(GrpcCall.Pairs(e.Trailers)));
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException or HttpRequestException)
        {
            Closed("Closed: " + e.Message);
        }
    }

    List<KeyValuePair<string, string>> SafeTrailers()
    {
        try { return GrpcCall.Pairs(_trailers()); } catch (InvalidOperationException) { return []; }
    }

    static string Describe(List<KeyValuePair<string, string>> trailers) =>
        trailers.Count == 0 ? "" : " · trailers " + string.Join(", ", trailers.Select(t => $"{t.Key}: {t.Value}"));

    void LogIn(byte[] wire)
    {
        string data;
        try { data = ProtoCodec.Decode(_method.Output, wire); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A message that does not fit is shown and skipped; it never ends the call.
            Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "error", $"A message could not be read as {_method.Output.FullName}: {e.Message}", wire.Length));
            return;
        }
        data = Compact(data);
        var truncated = data.Length > 1_000_000;
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "in", "message", truncated ? data[..1_000_000] : data, wire.Length, truncated));
    }

    void Closed(string why)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "close", why, 0));
    }

    /// <summary>Sends one request message (client and bidirectional streaming). A message that does not fit throws <see cref="ProtoException"/>.</summary>
    public async Task SendAsync(string data, string? eventName = null)
    {
        if (_writer is null) throw new ProtocolException($"{_method.Path} takes one request, sent when the call starts.");
        var bytes = ProtoCodec.Encode(_method.Input, data);
        await WriteAsync(data, bytes).ConfigureAwait(false);
    }

    async Task WriteAsync(string json, byte[] bytes)
    {
        if (!IsOpen || _halfClosed) throw new ProtocolException("The call is closed for sending.");
        await _writeGate.WaitAsync(_cts.Token).ConfigureAwait(false);
        try { await _writer!.WriteAsync(bytes, _cts.Token).ConfigureAwait(false); }
        catch (RpcException e) { throw new ProtocolException($"Could not send: {GrpcCall.Reason(e)}", e); }
        catch (InvalidOperationException e) { throw new ProtocolException($"Could not send: {e.Message}", e); }
        finally { _writeGate.Release(); }
        LogOut(json, bytes.Length);
    }

    /// <summary>Client and bidirectional calls: no more requests; the server answers and ends the call (runs use this).</summary>
    public async Task CompleteRequestsAsync()
    {
        if (_writer is null || _halfClosed || !IsOpen) return;
        _halfClosed = true;
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try { await _writer.CompleteAsync().ConfigureAwait(false); }
        catch (Exception e) when (e is RpcException or InvalidOperationException) { }
        finally { _writeGate.Release(); }
    }

    /// <summary>Client and bidirectional calls: no more requests (the server answers and ends). Server streaming: cancels.</summary>
    public async Task CloseAsync()
    {
        if (!IsOpen) return;
        if (_writer is not null && !_halfClosed)
        {
            _halfClosed = true;
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try { await _writer.CompleteAsync().ConfigureAwait(false); }
            catch (Exception e) when (e is RpcException or InvalidOperationException) { }
            finally { _writeGate.Release(); }
            // Give the server a moment to finish; then stop waiting.
            if (await Task.WhenAny(Completion, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) == Completion) return;
        }
        _cts.Cancel();
        await Completion.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        try { await Completion.ConfigureAwait(false); } catch (Exception) { }
        _call.Dispose();
        _channel.Dispose();
        _cts.Dispose();
    }
}
