using System.Net.Http.Headers;
using System.Text;

namespace Anwebte.Protocols;

public sealed record SseEvent(string Event, string Data, string? Id, bool Truncated = false);

/// <summary>The text/event-stream format, fed in pieces of any size (WHATWG HTML, server-sent events).</summary>
/// A line or an event's data past <c>maxChars</c> is cut (and the event marked truncated), so an endless line never grows memory.
public sealed class SseParser(int maxChars = 1_000_000)
{
    readonly int _max = Math.Max(16, maxChars);
    readonly StringBuilder _line = new();
    bool _lineCut;
    bool _dataCut;
    StringBuilder? _data;
    string? _type;
    string? _lastId;
    bool _lastWasCr;
    bool _started;

    /// <summary>The reconnection time the stream asked for, in ms (0: none).</summary>
    public int Retry { get; private set; }
    public string? LastEventId => _lastId;
    /// <summary>Characters held for the line and event being read.</summary>
    public int BufferedChars => _line.Length + (_data?.Length ?? 0);

    public IEnumerable<SseEvent> Feed(string chunk)
    {
        var events = new List<SseEvent>();
        foreach (var c in chunk)
        {
            if (!_started) { _started = true; if (c == '\uFEFF') continue; }
            if (c == '\n')
            {
                if (_lastWasCr) { _lastWasCr = false; continue; }
                Line(events);
            }
            else if (c == '\r') { Line(events); _lastWasCr = true; }
            else
            {
                _lastWasCr = false;
                if (_line.Length < _max) _line.Append(c); else _lineCut = true;
            }
        }
        return events;
    }

    void Line(List<SseEvent> events)
    {
        var line = _line.ToString();
        var lineCut = _lineCut;
        _line.Clear();
        _lineCut = false;
        if (line.Length == 0)
        {
            // The data buffer ends with one newline per data line; the last one is not part of the data.
            if (_data is not null)
                events.Add(new SseEvent(_type is { Length: > 0 } t ? t : "message", _data.Length > 0 && _data[^1] == '\n' ? _data.ToString(0, _data.Length - 1) : _data.ToString(), _lastId, _dataCut));
            _data = null;
            _dataCut = false;
            _type = null;
            return;
        }
        if (line[0] == ':') return;
        var colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? "" : line[(colon + 1)..];
        if (value.StartsWith(' ')) value = value[1..];
        switch (field)
        {
            case "data":
                _data ??= new StringBuilder();
                if (lineCut) _dataCut = true;
                var room = _max - _data.Length - 1;
                if (room <= 0) { _dataCut = true; break; }
                if (value.Length > room) { value = value[..room]; _dataCut = true; }
                _data.Append(value).Append('\n');
                break;
            case "event": _type = value; break;
            case "id": if (!value.Contains('\0')) _lastId = value; break;
            case "retry": if (value.Length > 0 && value.All(char.IsAsciiDigit) && int.TryParse(value, out var ms)) Retry = ms; break;
        }
    }
}

public sealed record SseOptions(Uri Url, IReadOnlyList<KeyValuePair<string, string>> Headers, HttpMessageInvoker? Invoker, string? LastEventId, int MaxMessages = 10_000);

/// <summary>A Server-Sent Events stream: a long GET whose events go to <see cref="Log"/>. It only receives.</summary>
public sealed class SseSession : IStreamSession
{
    readonly CancellationTokenSource _cts = new();
    readonly HttpResponseMessage _response;
    readonly SseParser _parser = new();
    int _closed;

    SseSession(HttpResponseMessage response, int max)
    {
        _response = response;
        Log = new MessageLog(max);
    }

    public MessageLog Log { get; }
    public bool IsOpen => Volatile.Read(ref _closed) == 0;
    public Task Completion { get; private set; } = Task.CompletedTask;
    public string? LastEventId => _parser.LastEventId;

    public static async Task<SseSession> ConnectAsync(SseOptions options, CancellationToken ct)
    {
        var msg = new HttpRequestMessage(HttpMethod.Get, options.Url);
        foreach (var (k, v) in options.Headers) msg.Headers.TryAddWithoutValidation(k, v);
        if (!msg.Headers.Accept.Any()) msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        msg.Headers.CacheControl ??= new CacheControlHeaderValue { NoCache = true };
        if (options.LastEventId is { Length: > 0 } last) msg.Headers.TryAddWithoutValidation("Last-Event-ID", last);
        var invoker = options.Invoker ?? new HttpMessageInvoker(new SocketsHttpHandler());
        HttpResponseMessage response;
        try { response = await invoker.SendAsync(msg, ct).ConfigureAwait(false); }
        catch (HttpRequestException e) { throw new ProtocolException($"Could not connect to {options.Url}: {e.Message}", e); }
        if (!response.IsSuccessStatusCode)
        {
            var status = $"{(int)response.StatusCode} {response.ReasonPhrase}";
            response.Dispose();
            throw new ProtocolException($"{options.Url} answered {status}, not an event stream.");
        }
        if (response.Content.Headers.ContentType?.MediaType is { } type && !type.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            response.Dispose();
            throw new ProtocolException($"{options.Url} sent {type}, not text/event-stream.");
        }
        var session = new SseSession(response, options.MaxMessages);
        session.Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "open", $"Connected to {options.Url}" + (options.LastEventId is { Length: > 0 } l ? $" · resuming after {l}" : ""), 0));
        session.Completion = Task.Run(session.ReadLoop);
        return session;
    }

    async Task ReadLoop()
    {
        try
        {
            await using var stream = await _response.Content.ReadAsStreamAsync(_cts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var buffer = new char[8192];
            while (true)
            {
                var n = await reader.ReadAsync(buffer.AsMemory(), _cts.Token).ConfigureAwait(false);
                if (n == 0) break;
                foreach (var e in _parser.Feed(new string(buffer, 0, n)))
                {
                    var size = Encoding.UTF8.GetByteCount(e.Data);
                    Log.Add(new ProtocolMessage(DateTimeOffset.Now, "in", "event", e.Data, size, e.Truncated, e.Event));
                }
            }
            Closed("Closed: the server ended the stream");
        }
        catch (OperationCanceledException) { Closed("Closed"); }
        catch (Exception e) when (e is IOException or HttpRequestException or ObjectDisposedException) { Closed("Connection lost: " + e.Message); }
    }

    void Closed(string why)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "close", why, 0));
    }

    Task IStreamSession.SendAsync(string data, string? eventName) => throw new ProtocolException("Server-Sent Events only receive; there is nothing to send.");

    public async Task CloseAsync()
    {
        _cts.Cancel();
        try { await Completion.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (TimeoutException) { }
        Closed("Closed");
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        _response.Dispose();
        _cts.Dispose();
    }
}
