namespace Anwebte.Core.Auth;

public enum AuthFieldKind { Text, Secret, Choice, Bool, Multiline, File }

/// <summary>Describes one input of an auth scheme, so the editor can be built from data.</summary>
public sealed record AuthField(string Name, string Label, AuthFieldKind Kind, string? Default = null, IReadOnlyList<string>? Choices = null, string? Hint = null);

/// <summary>One auth scheme. Fields arrive with variables resolved and vault values filled in.</summary>
public interface IAuthApplier
{
    string Type { get; }
    string Label { get; }
    IReadOnlyList<AuthField> Fields { get; }
    void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> fields);
}

/// <summary>Schemes that answer a 401 challenge (Digest, NTLM): given the rejected exchange, return a request to send once more, or null.</summary>
public interface IAuthHandshake
{
    Task<HttpRequestMessage?> OnResponseAsync(HttpRequestMessage sent, HttpResponseMessage response, IReadOnlyDictionary<string, string> fields, CancellationToken ct);
}

/// <summary>Schemes that must do async work before the request goes out (fetching or refreshing an OAuth 2 token).</summary>
public interface IAuthPreflight
{
    Task PrepareAsync(HttpRequestMessage message, IReadOnlyDictionary<string, string> fields, AuthContext context, CancellationToken ct);
}

/// <summary>What a preflight may need besides fields: the vault and where the auth lives.</summary>
public sealed record AuthContext(State.SecretVault Vault, string OwnerPath, Func<string, string> Resolve)
{
    /// <summary>How auth side requests (token endpoints) are sent: through the engine's network settings.</summary>
    public OAuth2Flows.Sender? Send { get; init; }
}
