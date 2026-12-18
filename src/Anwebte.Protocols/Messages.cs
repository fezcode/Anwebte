namespace Anwebte.Protocols;

/// <summary>One entry of a connection's timeline. Direction: in, out or system; Type: text, binary (Data is base64), open, close, error, or an event name.</summary>
public sealed record ProtocolMessage(DateTimeOffset At, string Direction, string Type, string Data, long Size, bool Truncated = false, string? Event = null);

public sealed class ProtocolException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A connection's messages, newest last, capped: past the cap the oldest go and are counted.</summary>
public sealed class MessageLog(int capacity = 10_000)
{
    readonly LinkedList<ProtocolMessage> _items = new();
    readonly object _gate = new();
    long _dropped;

    public int Capacity { get; } = Math.Max(1, capacity);

    /// <summary>Raised after a message is added (on the connection's thread; listeners batch their UI updates).</summary>
    public event Action<ProtocolMessage>? Added;

    public void Add(ProtocolMessage m)
    {
        lock (_gate)
        {
            _items.AddLast(m);
            while (_items.Count > Capacity) { _items.RemoveFirst(); _dropped++; }
        }
        Added?.Invoke(m);
    }

    public int Count { get { lock (_gate) return _items.Count; } }
    public long Dropped { get { lock (_gate) return _dropped; } }
    public IReadOnlyList<ProtocolMessage> Snapshot() { lock (_gate) return _items.ToList(); }

    public void Clear() { lock (_gate) { _items.Clear(); _dropped = 0; } }
}

/// <summary>An open streaming connection (WebSocket, Socket.IO, SSE) as the app and the runner drive it.</summary>
public interface IStreamSession : IAsyncDisposable
{
    MessageLog Log { get; }
    bool IsOpen { get; }
    Task Completion { get; }
    /// <summary>Sends a text message (a Socket.IO event when <paramref name="eventName"/> is given; SSE cannot send).</summary>
    Task SendAsync(string data, string? eventName = null);
    Task CloseAsync();
}
