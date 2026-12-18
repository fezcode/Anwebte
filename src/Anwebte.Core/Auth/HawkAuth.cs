using System.Security.Cryptography;
using System.Text;

namespace Anwebte.Core.Auth;

/// <summary>Hawk request authentication (header scheme, optional payload hash).</summary>
public sealed class HawkAuth : IAuthApplier
{
    public string Type => "hawk";
    public string Label => "Hawk";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("id", "Hawk auth ID", AuthFieldKind.Text),
        new("auth_key", "Hawk auth key", AuthFieldKind.Secret),
        new("algorithm", "Algorithm", AuthFieldKind.Choice, "sha256", ["sha256", "sha1"]),
        new("user", "User", AuthFieldKind.Text),
        new("nonce", "Nonce", AuthFieldKind.Text, Hint: "Empty: random"),
        new("ext", "ext", AuthFieldKind.Text),
        new("app", "app", AuthFieldKind.Text),
        new("dlg", "dlg", AuthFieldKind.Text),
        new("timestamp", "Timestamp", AuthFieldKind.Text, Hint: "Empty: now"),
        new("include_payload_hash", "Include payload hash", AuthFieldKind.Bool, "false"),
    ];

    public void Apply(HttpRequestMessage m, IReadOnlyDictionary<string, string> f)
    {
        var uri = m.RequestUri!;
        var ts = f.GetValueOrDefault("timestamp") is { Length: > 0 } t ? t : DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var nonce = f.GetValueOrDefault("nonce") is { Length: > 0 } n ? n : SigningSupport.Base64Url(RandomNumberGenerator.GetBytes(6));
        var sha1 = f.GetValueOrDefault("algorithm") == "sha1";
        string Hash(byte[] data) => Convert.ToBase64String(sha1 ? SHA1.HashData(data) : SHA256.HashData(data));
        var payloadHash = "";
        if (f.GetValueOrDefault("include_payload_hash") == "true")
        {
            var ct = m.Content?.Headers.ContentType?.MediaType ?? "";
            var body = SigningSupport.Body(m);
            payloadHash = Hash(Encoding.UTF8.GetBytes($"hawk.1.payload\n{ct}\n{Encoding.UTF8.GetString(body)}\n"));
        }
        var ext = f.GetValueOrDefault("ext", "");
        var app = f.GetValueOrDefault("app", "");
        var dlg = f.GetValueOrDefault("dlg", "");
        var normalized = $"hawk.1.header\n{ts}\n{nonce}\n{m.Method.Method.ToUpperInvariant()}\n{uri.PathAndQuery}\n{uri.Host.ToLowerInvariant()}\n{uri.Port}\n{payloadHash}\n{ext}\n";
        if (app.Length > 0) normalized += $"{app}\n{dlg}\n";
        var key = Encoding.UTF8.GetBytes(f.GetValueOrDefault("auth_key", ""));
        var mac = Convert.ToBase64String(sha1 ? HMACSHA1.HashData(key, Encoding.UTF8.GetBytes(normalized)) : HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(normalized)));
        var sb = new StringBuilder($"Hawk id=\"{f.GetValueOrDefault("id", "")}\", ts=\"{ts}\", nonce=\"{nonce}\"");
        if (payloadHash.Length > 0) sb.Append($", hash=\"{payloadHash}\"");
        if (ext.Length > 0) sb.Append($", ext=\"{ext}\"");
        sb.Append($", mac=\"{mac}\"");
        if (app.Length > 0) sb.Append($", app=\"{app}\"");
        if (dlg.Length > 0) sb.Append($", dlg=\"{dlg}\"");
        m.Headers.TryAddWithoutValidation("Authorization", sb.ToString());
    }
}
