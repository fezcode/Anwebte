using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Http;

/// <summary>Everything needed to turn a request spec into an HTTP message.</summary>
public sealed record RequestContext(
    RequestSpec Spec, AuthSpec EffectiveAuth, string AuthOwnerPath, VariableScopes Scopes, SecretVault Vault, string WorkspaceRoot);

public sealed class PreparedRequest
{
    public required HttpRequestMessage Message { get; init; }
    public required string ResolvedUrl { get; init; }
    public required IReadOnlyList<VariableUse> Unresolved { get; init; }
}
