using Anwebte.Core.Model;

namespace Anwebte.Core.Run;

/// <summary>Runs a streaming request (WebSocket, Socket.IO, SSE) as one step of a run: implemented in Anwebte.Protocols.</summary>
public interface IStreamStepRunner
{
    Task<SendOutcome> RunAsync(RequestItem item, RequestSpec spec, SendOptions options, CancellationToken ct);

    /// <summary>Whether this runner takes the step (a streaming kind, or a gRPC request whose method streams).</summary>
    Task<bool> TakesAsync(RequestItem item, RequestSpec spec, SendOptions options, CancellationToken ct) => Task.FromResult(RequestKinds.IsStreaming(spec.Kind));
}
