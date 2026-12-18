using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anwebte.Core.Auth;

/// <summary>OAuth 2.0 grants: client credentials, password, refresh, authorization code (+PKCE) and implicit through the system browser.</summary>
public static class OAuth2Flows
{
    /// <summary>Sends a token request. The engine passes its own (proxy, certificates, CA); the fallback never follows redirects.</summary>
    public delegate Task<HttpResponseMessage> Sender(HttpRequestMessage request, CancellationToken ct);

    static readonly HttpClient Fallback = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };

    static Sender Default => (r, ct) => Fallback.SendAsync(r, ct);

    public static Task<OAuth2Token> ClientCredentialsAsync(IReadOnlyDictionary<string, string> f, CancellationToken ct, Sender? send = null) =>
        TokenRequestAsync(f, new() { ["grant_type"] = "client_credentials" }, ct, send);

    public static Task<OAuth2Token> PasswordAsync(IReadOnlyDictionary<string, string> f, CancellationToken ct, Sender? send = null) =>
        TokenRequestAsync(f, new()
        {
            ["grant_type"] = "password",
            ["username"] = f.GetValueOrDefault("username", ""),
            ["password"] = f.GetValueOrDefault("password", ""),
        }, ct, send);

    public static async Task<OAuth2Token> RefreshAsync(IReadOnlyDictionary<string, string> f, string refreshToken, CancellationToken ct, Sender? send = null)
    {
        var t = await TokenRequestAsync(f, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, ct, send).ConfigureAwait(false);
        return t.RefreshToken is null ? t with { RefreshToken = refreshToken } : t;
    }

    /// <summary>Opens the authorize URL with <paramref name="openBrowser"/>, waits on the loopback redirect, exchanges the code.</summary>
    public static async Task<OAuth2Token> AuthorizationCodeAsync(IReadOnlyDictionary<string, string> f, Func<Uri, Task> openBrowser, TimeSpan timeout,
        CancellationToken ct, Sender? send = null)
    {
        var authorize = CheckedBase(f.GetValueOrDefault("auth_url", ""));
        using var listener = new LoopbackListener(f.GetValueOrDefault("redirect_uri"));
        var state = Random(16);
        var verifier = Random(48);
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = f.GetValueOrDefault("client_id", ""),
            ["redirect_uri"] = listener.RedirectUri,
            ["state"] = state,
        };
        AddOptional(query, f, "scope", "audience", "resource");
        var pkce = f.GetValueOrDefault("pkce", "");
        if (pkce is "S256" or "plain")
        {
            query["code_challenge"] = pkce == "S256" ? Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) : verifier;
            query["code_challenge_method"] = pkce;
        }
        var waiting = listener.WaitForQueryAsync(listener.CallbackPath, forwardFragment: false, timeout, ct);
        await openBrowser(BuildUri(authorize, query)).ConfigureAwait(false);
        var result = await waiting.ConfigureAwait(false);
        if (result.TryGetValue("error", out var error)) throw new AuthException($"Authorization was refused: {error} {result.GetValueOrDefault("error_description")}".Trim());
        if (result.GetValueOrDefault("state") != state) throw new AuthException("The sign-in answer did not match this request (state mismatch).");
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = result.GetValueOrDefault("code", ""),
            ["redirect_uri"] = listener.RedirectUri,
        };
        if (pkce is "S256" or "plain") form["code_verifier"] = verifier;
        return await TokenRequestAsync(f, form, ct, send).ConfigureAwait(false);
    }

    public static async Task<OAuth2Token> ImplicitAsync(IReadOnlyDictionary<string, string> f, Func<Uri, Task> openBrowser, TimeSpan timeout, CancellationToken ct)
    {
        var authorize = CheckedBase(f.GetValueOrDefault("auth_url", ""));
        using var listener = new LoopbackListener(f.GetValueOrDefault("redirect_uri"));
        var state = Random(16);
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "token",
            ["client_id"] = f.GetValueOrDefault("client_id", ""),
            ["redirect_uri"] = listener.RedirectUri,
            ["state"] = state,
        };
        AddOptional(query, f, "scope", "audience", "resource");
        var waiting = listener.WaitForQueryAsync("/token", forwardFragment: true, timeout, ct);
        await openBrowser(BuildUri(authorize, query)).ConfigureAwait(false);
        var result = await waiting.ConfigureAwait(false);
        if (result.TryGetValue("error", out var error)) throw new AuthException($"Authorization was refused: {error}");
        if (result.GetValueOrDefault("state") != state) throw new AuthException("The sign-in answer did not match this request (state mismatch).");
        return new OAuth2Token(result.GetValueOrDefault("access_token", ""), null,
            int.TryParse(result.GetValueOrDefault("expires_in"), out var s) ? DateTimeOffset.UtcNow.AddSeconds(s) : null,
            result.GetValueOrDefault("token_type", "Bearer"), result.GetValueOrDefault("scope", ""));
    }

    static async Task<OAuth2Token> TokenRequestAsync(IReadOnlyDictionary<string, string> f, Dictionary<string, string> form, CancellationToken ct, Sender? send)
    {
        var url = f.GetValueOrDefault("access_token_url", "");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new AuthException("Set an http(s) access token URL first.");
        AddOptional(form, f, "scope", "audience", "resource");
        using var req = new HttpRequestMessage(HttpMethod.Post, uri);
        var id = f.GetValueOrDefault("client_id", "");
        var secret = f.GetValueOrDefault("client_secret", "");
        if (f.GetValueOrDefault("client_authentication", "basic") == "body")
        {
            form["client_id"] = id;
            if (secret.Length > 0) form["client_secret"] = secret;
        }
        else req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(id)}:{Uri.EscapeDataString(secret)}")));
        req.Content = new FormUrlEncodedContent(form);
        req.Headers.Accept.ParseAdd("application/json");
        HttpResponseMessage resp;
        try { resp = await (send ?? Default)(req, ct).ConfigureAwait(false); }
        catch (HttpRequestException e) { throw new AuthException($"Could not reach the token endpoint: {e.Message}", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new AuthException("The token endpoint did not answer in time.", e); }
        using (resp)
        {
            // Never follow a redirect with client secrets, passwords or codes in the body.
            if ((int)resp.StatusCode is >= 300 and < 400)
                throw new AuthException($"The token endpoint redirected to {resp.Headers.Location}; ANWEBTE does not resend credentials to a redirect. Use the final URL.");
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonElement json;
            try { json = JsonDocument.Parse(text).RootElement; }
            catch (JsonException) { throw new AuthException($"The token endpoint answered {(int)resp.StatusCode} without JSON."); }
            if (json.ValueKind != JsonValueKind.Object) throw new AuthException($"The token endpoint answered {(int)resp.StatusCode} with JSON that is not an object.");
            if (!resp.IsSuccessStatusCode || !json.TryGetProperty("access_token", out var at))
            {
                var err = json.TryGetProperty("error", out var e) ? e.GetString() : $"HTTP {(int)resp.StatusCode}";
                var desc = json.TryGetProperty("error_description", out var d) ? " " + d.GetString() : "";
                throw new AuthException($"The token endpoint refused: {err}{desc}");
            }
            string? Str(string name) => json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            DateTimeOffset? expires = json.TryGetProperty("expires_in", out var ex) && ex.TryGetInt64(out var secs) ? DateTimeOffset.UtcNow.AddSeconds(secs) : null;
            return new OAuth2Token(at.GetString() ?? "", Str("refresh_token"), expires, Str("token_type") ?? "Bearer", Str("scope") ?? "", Str("id_token"));
        }
    }

    static void AddOptional(Dictionary<string, string> target, IReadOnlyDictionary<string, string> f, params string[] keys)
    {
        foreach (var k in keys)
            if (f.GetValueOrDefault(k) is { Length: > 0 } v) target[k] = v;
    }

    /// <summary>Only http(s) authorization URLs are opened: the value can come from a collection someone else committed.</summary>
    static string CheckedBase(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            throw new AuthException("The authorization URL must be an http:// or https:// address.");
        return baseUrl;
    }

    static Uri BuildUri(string baseUrl, Dictionary<string, string> query)
    {
        var q = string.Join("&", query.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
        return new Uri(baseUrl + (baseUrl.Contains('?') ? "&" : "?") + q);
    }

    static string Random(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
