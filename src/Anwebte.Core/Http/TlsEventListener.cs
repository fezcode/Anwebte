using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;

namespace Anwebte.Core.Http;

/// <summary>
/// Times TLS handshakes from System.Net.Security events. The connect callback queues its recorder under the
/// target host; the client-side HandshakeStart event claims it and keeps it in an AsyncLocal for HandshakeStop,
/// which is raised on the same handshake flow.
/// </summary>
internal sealed class TlsEventListener : EventListener
{
    public static readonly TlsEventListener Instance = new();
    static readonly ConcurrentDictionary<string, ConcurrentQueue<TimingRecorder>> Pending = new(StringComparer.OrdinalIgnoreCase);

    public static void Expect(string host, TimingRecorder rec) =>
        Pending.GetOrAdd(host, _ => new ConcurrentQueue<TimingRecorder>()).Enqueue(rec);

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "System.Net.Security") EnableEvents(source, EventLevel.Informational);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        switch (e.EventName)
        {
            case "HandshakeStart":
                if (e.Payload is not { Count: >= 2 } p || p[0] is true) return;
                var host = p[1] as string ?? "";
                if (Claim(host) is { } rec)
                {
                    rec.TlsStart = Stopwatch.GetTimestamp();
                    TimingRecorder.Current.Value = rec;
                }
                break;
            case "HandshakeStop":
            case "HandshakeFailed":
                if (TimingRecorder.Current.Value is { TlsStart: > 0, TlsStop: 0 } r) r.TlsStop = Stopwatch.GetTimestamp();
                break;
        }
    }

    static TimingRecorder? Claim(string host)
    {
        if (Pending.TryGetValue(host, out var q) && q.TryDequeue(out var rec)) return rec;
        // No SNI host (IP literal): take the only pending recorder if there is exactly one.
        var nonEmpty = Pending.Values.Where(x => !x.IsEmpty).ToList();
        return nonEmpty.Count == 1 && nonEmpty[0].TryDequeue(out var only) ? only : null;
    }
}
