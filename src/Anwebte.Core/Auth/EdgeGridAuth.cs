using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Anwebte.Core.Auth;

/// <summary>Akamai EdgeGrid (EG1-HMAC-SHA256).</summary>
public sealed class EdgeGridAuth : IAuthApplier
{
    public string Type => "edgegrid";
    public string Label => "Akamai EdgeGrid";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("access_token", "Access token", AuthFieldKind.Secret),
        new("client_token", "Client token", AuthFieldKind.Secret),
        new("client_secret", "Client secret", AuthFieldKind.Secret),
        new("headers_to_sign", "Headers to sign", AuthFieldKind.Text, Hint: "Comma separated"),
        new("max_body", "Max body to sign (bytes)", AuthFieldKind.Text, "131072"),
        new("nonce", "Nonce", AuthFieldKind.Text, Hint: "Empty: random"),
        new("timestamp", "Timestamp", AuthFieldKind.Text, Hint: "Empty: now"),
    ];

    public void Apply(HttpRequestMessage m, IReadOnlyDictionary<string, string> f)
    {
        var uri = m.RequestUri!;
        var ts = f.GetValueOrDefault("timestamp") is { Length: > 0 } t ? t : DateTime.UtcNow.ToString("yyyyMMdd'T'HH:mm:ss+0000", CultureInfo.InvariantCulture);
        var nonce = f.GetValueOrDefault("nonce") is { Length: > 0 } n ? n : Guid.NewGuid().ToString();
        var prefix = $"EG1-HMAC-SHA256 client_token={f.GetValueOrDefault("client_token", "")};access_token={f.GetValueOrDefault("access_token", "")};timestamp={ts};nonce={nonce};";

        var headers = (f.GetValueOrDefault("headers_to_sign") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => m.Headers.TryGetValues(name, out var v) ? $"{name.ToLowerInvariant()}:{string.Join(" ", string.Join(",", v).Split(' ', StringSplitOptions.RemoveEmptyEntries))}" : null)
            .Where(h => h is not null);
        var contentHash = "";
        if (m.Method == HttpMethod.Post && m.Content is not null)
        {
            var body = SigningSupport.Body(m);
            var max = int.TryParse(f.GetValueOrDefault("max_body"), out var mb) ? mb : 131072;
            if (body.Length > max) body = body[..max];
            if (body.Length > 0) contentHash = Convert.ToBase64String(SHA256.HashData(body));
        }
        var data = string.Join("\t", m.Method.Method.ToUpperInvariant(), uri.Scheme, uri.Host, uri.PathAndQuery, string.Join("\t", headers), contentHash, prefix);
        var signingKey = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(f.GetValueOrDefault("client_secret", "")), Encoding.UTF8.GetBytes(ts)));
        var signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes(data)));
        m.Headers.TryAddWithoutValidation("Authorization", prefix + "signature=" + signature);
    }
}
