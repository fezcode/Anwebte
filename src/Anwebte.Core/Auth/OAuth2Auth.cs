namespace Anwebte.Core.Auth;

/// <summary>
/// OAuth 2.0: uses a pasted access token, else the stored token (refreshing it when expired), else fetches one on its own
/// for grants that need no browser (client credentials, password). Browser grants are started from the auth panel.
/// </summary>
public sealed class OAuth2Auth : IAuthApplier, IAuthPreflight
{
    public string Type => "oauth2";
    public string Label => "OAuth 2.0";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("grant", "Grant type", AuthFieldKind.Choice, "authorization_code", ["authorization_code", "client_credentials", "password", "implicit"]),
        new("auth_url", "Authorization URL", AuthFieldKind.Text),
        new("access_token_url", "Access token URL", AuthFieldKind.Text),
        new("client_id", "Client ID", AuthFieldKind.Text),
        new("client_secret", "Client secret", AuthFieldKind.Secret),
        new("scope", "Scope", AuthFieldKind.Text),
        new("audience", "Audience", AuthFieldKind.Text),
        new("resource", "Resource", AuthFieldKind.Text),
        new("redirect_uri", "Redirect URI", AuthFieldKind.Text, Hint: "Empty: a free port on 127.0.0.1"),
        new("pkce", "PKCE", AuthFieldKind.Choice, "S256", ["S256", "plain", "off"]),
        new("username", "Username (password grant)", AuthFieldKind.Text),
        new("password", "Password (password grant)", AuthFieldKind.Secret),
        new("client_authentication", "Send client credentials", AuthFieldKind.Choice, "basic", ["basic", "body"]),
        new("token_name", "Token name", AuthFieldKind.Text, "default"),
        new("header_prefix", "Header prefix", AuthFieldKind.Text, "Bearer"),
        new("add_to", "Add token to", AuthFieldKind.Choice, "header", ["header", "query"]),
        new("access_token", "Access token (paste to use directly)", AuthFieldKind.Secret),
    ];

    public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> fields) { }

    public async Task PrepareAsync(HttpRequestMessage message, IReadOnlyDictionary<string, string> f, AuthContext context, CancellationToken ct)
    {
        var token = f.GetValueOrDefault("access_token") is { Length: > 0 } pasted ? pasted : await TokenAsync(f, context, ct).ConfigureAwait(false);
        if (token is null) return;
        if (f.GetValueOrDefault("add_to") == "query")
        {
            var uri = message.RequestUri!.OriginalString;
            message.RequestUri = new Uri(uri + (uri.Contains('?') ? "&" : "?") + "access_token=" + Uri.EscapeDataString(token));
        }
        else
        {
            var prefix = f.GetValueOrDefault("header_prefix") is { } p ? p : "Bearer";
            message.Headers.Remove("Authorization");
            message.Headers.TryAddWithoutValidation("Authorization", (prefix.Length > 0 ? prefix + " " : "") + token);
        }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates = new();

    /// <summary>One fetch or refresh per token at a time: with rotating refresh tokens a second refresh would be rejected.</summary>
    static async Task<string?> TokenAsync(IReadOnlyDictionary<string, string> f, AuthContext context, CancellationToken ct)
    {
        var store = new OAuth2TokenStore(context.Vault);
        var name = f.GetValueOrDefault("token_name") is { Length: > 0 } n ? n : "default";
        var current = store.Get(context.OwnerPath, name);
        if (current is not null && current.IsValid(DateTimeOffset.UtcNow)) return current.AccessToken;
        var gate = Gates.GetOrAdd(context.OwnerPath + "|" + name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await TokenLockedAsync(f, context, store, name, ct).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    static async Task<string?> TokenLockedAsync(IReadOnlyDictionary<string, string> f, AuthContext context, OAuth2TokenStore store, string name, CancellationToken ct)
    {
        var stored = store.Get(context.OwnerPath, name);
        if (stored is not null && stored.IsValid(DateTimeOffset.UtcNow)) return stored.AccessToken;
        OAuth2Token? fresh = null;
        if (stored?.RefreshToken is { Length: > 0 } refresh)
        {
            try { fresh = await OAuth2Flows.RefreshAsync(f, refresh, ct, context.Send).ConfigureAwait(false); }
            catch (AuthException) { fresh = null; }
        }
        if (fresh is null)
        {
            fresh = f.GetValueOrDefault("grant") switch
            {
                "client_credentials" => await OAuth2Flows.ClientCredentialsAsync(f, ct, context.Send).ConfigureAwait(false),
                "password" => await OAuth2Flows.PasswordAsync(f, ct, context.Send).ConfigureAwait(false),
                _ => null,
            };
        }
        if (fresh is null) return stored?.AccessToken;
        store.Save(context.OwnerPath, name, fresh);
        return fresh.AccessToken;
    }
}
