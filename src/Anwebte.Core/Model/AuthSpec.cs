namespace Anwebte.Core.Model;

/// <summary>
/// Auth settings of a request, folder or collection. Field values marked in <see cref="VaultFields"/>
/// live in the local secret vault, never in workspace files.
/// </summary>
public sealed class AuthSpec
{
    /// <summary>Field names whose literal values are secrets.</summary>
    public static readonly IReadOnlySet<string> SensitiveFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "password", "token", "value", "client_secret", "secret_key", "session_token", "consumer_secret",
        "token_secret", "auth_key", "access_token", "refresh_token", "passphrase", "private_key", "client_token", "secret",
    };

    public string Type { get; set; } = "inherit";
    public OrderedDictionary<string, string> Fields { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> VaultFields { get; set; } = new(StringComparer.Ordinal);

    /// <summary>True when the value is exactly one <c>{{variable}}</c> reference.</summary>
    public static bool IsSingleVariable(string value)
    {
        var v = value.Trim();
        return v.Length > 4 && v.StartsWith("{{", StringComparison.Ordinal) && v.EndsWith("}}", StringComparison.Ordinal)
            && v.IndexOf("{{", 2, StringComparison.Ordinal) < 0;
    }

    public AuthSpec Clone() => new()
    {
        Type = Type,
        Fields = new OrderedDictionary<string, string>(Fields, StringComparer.Ordinal),
        VaultFields = new HashSet<string>(VaultFields, StringComparer.Ordinal),
    };
}
