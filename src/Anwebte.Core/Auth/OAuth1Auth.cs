using System.Security.Cryptography;
using System.Text;

namespace Anwebte.Core.Auth;

/// <summary>OAuth 1.0a request signing (RFC 5849): HMAC-SHA1/256/512, PLAINTEXT, RSA-SHA1/256.</summary>
public sealed class OAuth1Auth : IAuthApplier
{
    public string Type => "oauth1";
    public string Label => "OAuth 1.0";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("signature_method", "Signature method", AuthFieldKind.Choice, "HMAC-SHA1", ["HMAC-SHA1", "HMAC-SHA256", "HMAC-SHA512", "PLAINTEXT", "RSA-SHA1", "RSA-SHA256"]),
        new("consumer_key", "Consumer key", AuthFieldKind.Text),
        new("consumer_secret", "Consumer secret", AuthFieldKind.Secret),
        new("token", "Access token", AuthFieldKind.Secret),
        new("token_secret", "Token secret", AuthFieldKind.Secret),
        new("private_key", "Private key (PEM, RSA methods)", AuthFieldKind.Secret),
        new("callback", "Callback URL", AuthFieldKind.Text),
        new("verifier", "Verifier", AuthFieldKind.Text),
        new("timestamp", "Timestamp", AuthFieldKind.Text, Hint: "Empty: now"),
        new("nonce", "Nonce", AuthFieldKind.Text, Hint: "Empty: random"),
        new("version", "Version", AuthFieldKind.Text, "1.0"),
        new("realm", "Realm", AuthFieldKind.Text),
        new("add_to", "Add to", AuthFieldKind.Choice, "header", ["header", "query", "body"]),
    ];

    public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> f)
    {
        var method = f.GetValueOrDefault("signature_method") is { Length: > 0 } m ? m : "HMAC-SHA1";
        var oauth = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["oauth_consumer_key"] = f.GetValueOrDefault("consumer_key", ""),
            ["oauth_signature_method"] = method,
            ["oauth_timestamp"] = f.GetValueOrDefault("timestamp") is { Length: > 0 } ts ? ts : DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
            ["oauth_nonce"] = f.GetValueOrDefault("nonce") is { Length: > 0 } n ? n : Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            ["oauth_version"] = f.GetValueOrDefault("version") is { Length: > 0 } v ? v : "1.0",
        };
        if (f.GetValueOrDefault("token") is { Length: > 0 } token) oauth["oauth_token"] = token;
        if (f.GetValueOrDefault("callback") is { Length: > 0 } cb) oauth["oauth_callback"] = cb;
        if (f.GetValueOrDefault("verifier") is { Length: > 0 } ver) oauth["oauth_verifier"] = ver;

        var form = FormParams(message);
        var sig = Signature(message.Method.Method, message.RequestUri!, form, oauth, method,
            f.GetValueOrDefault("consumer_secret", ""), f.GetValueOrDefault("token_secret", ""), f.GetValueOrDefault("private_key"));
        oauth["oauth_signature"] = sig;

        switch (f.GetValueOrDefault("add_to", "header"))
        {
            case "query":
                var uri = message.RequestUri!.OriginalString;
                message.RequestUri = new Uri(uri + (uri.Contains('?') ? "&" : "?") + string.Join("&", oauth.Select(p => Enc(p.Key) + "=" + Enc(p.Value))));
                break;
            default:
                var realm = f.GetValueOrDefault("realm") is { Length: > 0 } r ? $"realm=\"{r}\", " : "";
                message.Headers.TryAddWithoutValidation("Authorization", "OAuth " + realm + string.Join(", ", oauth.Select(p => $"{Enc(p.Key)}=\"{Enc(p.Value)}\"")));
                break;
        }
    }

    static List<KeyValuePair<string, string>> FormParams(HttpRequestMessage message)
    {
        if (message.Content?.Headers.ContentType?.MediaType != "application/x-www-form-urlencoded") return [];
        var body = message.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        return ParseQuery(body);
    }

    static List<KeyValuePair<string, string>> ParseQuery(string q) =>
        q.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p =>
        {
            var i = p.IndexOf('=');
            static string D(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));
            return i < 0 ? new KeyValuePair<string, string>(D(p), "") : new KeyValuePair<string, string>(D(p[..i]), D(p[(i + 1)..]));
        }).ToList();

    /// <summary>RFC 3986 percent-encoding as OAuth 1.0 requires.</summary>
    public static string Enc(string s) => Uri.EscapeDataString(s);

    public static string Signature(string method, Uri uri, IEnumerable<KeyValuePair<string, string>> form, IReadOnlyDictionary<string, string> oauth,
        string signatureMethod, string consumerSecret, string tokenSecret, string? privateKeyPem)
    {
        var key = Enc(consumerSecret) + "&" + Enc(tokenSecret);
        if (signatureMethod == "PLAINTEXT") return key;
        var all = ParseQuery(uri.Query).Concat(form).Concat(oauth)
            .Select(p => (K: Enc(p.Key), V: Enc(p.Value)))
            .OrderBy(p => p.K, StringComparer.Ordinal).ThenBy(p => p.V, StringComparer.Ordinal);
        var normalized = string.Join("&", all.Select(p => p.K + "=" + p.V));
        var baseUrl = $"{uri.Scheme.ToLowerInvariant()}://{uri.Host.ToLowerInvariant()}{(uri.IsDefaultPort ? "" : ":" + uri.Port)}{uri.AbsolutePath}";
        var baseString = method.ToUpperInvariant() + "&" + Enc(baseUrl) + "&" + Enc(normalized);
        var data = Encoding.ASCII.GetBytes(baseString);
        byte[] sig;
        switch (signatureMethod)
        {
            case "HMAC-SHA256": sig = HMACSHA256.HashData(Encoding.ASCII.GetBytes(key), data); break;
            case "HMAC-SHA512": sig = HMACSHA512.HashData(Encoding.ASCII.GetBytes(key), data); break;
            case "RSA-SHA1" or "RSA-SHA256":
                if (string.IsNullOrWhiteSpace(privateKeyPem)) throw new AuthException("OAuth 1.0 RSA signing needs a private key (PEM).");
                using (var rsa = RSA.Create())
                {
                    try { rsa.ImportFromPem(privateKeyPem); }
                    catch (ArgumentException e) { throw new AuthException("The OAuth 1.0 private key is not a valid PEM key.", e); }
                    sig = rsa.SignData(data, signatureMethod == "RSA-SHA1" ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
                break;
            default: sig = HMACSHA1.HashData(Encoding.ASCII.GetBytes(key), data); break;
        }
        return Convert.ToBase64String(sig);
    }
}
