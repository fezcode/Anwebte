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

    /// <summary>The auth scheme that was applied and its resolved fields (null when none).</summary>
    public Auth.IAuthApplier? AuthApplier { get; init; }
    public IReadOnlyDictionary<string, string> AuthFields { get; init; } = new Dictionary<string, string>();
    public Auth.AuthContext? AuthContext { get; init; }

    /// <summary>Headers carrying credentials; dropped when a redirect leaves the origin (plus Authorization and Cookie always).</summary>
    public IReadOnlySet<string> SensitiveHeaders { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
