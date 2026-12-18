using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Run;

/// <summary>Sends a unary gRPC request (implemented in Anwebte.Protocols); the pipeline runs scripts and tests around it.</summary>
public interface IGrpcSender
{
    Task<ResponseResult> SendAsync(RequestItem item, RequestSpec spec, VariableScopes scopes, CancellationToken ct);
}
