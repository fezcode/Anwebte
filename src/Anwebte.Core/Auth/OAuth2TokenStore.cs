using System.Text.Json;
using Anwebte.Core.State;

namespace Anwebte.Core.Auth;

public sealed record OAuth2Token(string AccessToken, string? RefreshToken, DateTimeOffset? ExpiresAt, string TokenType, string Scope, string? IdToken = null)
{
    public bool IsValid(DateTimeOffset now) => ExpiresAt is null || ExpiresAt > now.AddSeconds(30);
}

/// <summary>OAuth 2 tokens, kept only in the vault under oauth2/&lt;owner&gt;/&lt;name&gt;.</summary>
public sealed class OAuth2TokenStore(SecretVault vault)
{
    static string Key(string owner, string name) => $"oauth2/{owner}/{(name.Length == 0 ? "default" : name)}";

    public OAuth2Token? Get(string owner, string name)
    {
        var json = vault.Get(Key(owner, name));
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<OAuth2Token>(json); }
        catch (JsonException) { return null; }
    }

    public void Save(string owner, string name, OAuth2Token token)
    {
        vault.Set(Key(owner, name), JsonSerializer.Serialize(token));
        vault.Save();
    }

    public void Delete(string owner, string name)
    {
        vault.Set(Key(owner, name), null);
        vault.Save();
    }

    public IReadOnlyList<(string Name, OAuth2Token Token)> All(string owner)
    {
        var prefix = $"oauth2/{owner}/";
        return vault.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && !k[prefix.Length..].Contains('/'))
            .Select(k => (k[prefix.Length..], Get(owner, k[prefix.Length..])))
            .Where(t => t.Item2 is not null).Select(t => (t.Item1, t.Item2!)).ToList();
    }
}
