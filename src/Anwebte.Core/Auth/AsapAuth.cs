using System.Text.Json.Nodes;

namespace Anwebte.Core.Auth;

/// <summary>Atlassian ASAP: a short-lived RS256 JWT with iss, sub, aud, iat, exp, jti and a kid header.</summary>
public sealed class AsapAuth : IAuthApplier
{
    public string Type => "asap";
    public string Label => "ASAP (Atlassian)";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("algorithm", "Algorithm", AuthFieldKind.Choice, "RS256", ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"]),
        new("issuer", "Issuer", AuthFieldKind.Text),
        new("subject", "Subject", AuthFieldKind.Text),
        new("audience", "Audience", AuthFieldKind.Text),
        new("kid", "Key ID", AuthFieldKind.Text),
        new("private_key", "Private key (PEM)", AuthFieldKind.Secret),
        new("claims", "Additional claims (JSON)", AuthFieldKind.Multiline, "{}"),
        new("expiry", "Expires after (seconds)", AuthFieldKind.Text, "3600"),
    ];

    public void Apply(HttpRequestMessage m, IReadOnlyDictionary<string, string> f)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = new JsonObject();
        if (!string.IsNullOrWhiteSpace(f.GetValueOrDefault("claims")))
        {
            try
            {
                if (JsonNode.Parse(f["claims"]) is JsonObject extra)
                    foreach (var (k, v) in extra) payload[k] = v?.DeepClone();
            }
            catch (System.Text.Json.JsonException e) { throw new AuthException("ASAP additional claims are not valid JSON: " + e.Message, e); }
        }
        payload["iss"] = f.GetValueOrDefault("issuer", "");
        if (f.GetValueOrDefault("subject") is { Length: > 0 } sub) payload["sub"] = sub;
        payload["aud"] = f.GetValueOrDefault("audience", "");
        payload["iat"] = now;
        payload["exp"] = now + (long.TryParse(f.GetValueOrDefault("expiry"), out var e2) ? e2 : 3600);
        payload["jti"] = Guid.NewGuid().ToString();
        var header = new JsonObject { ["kid"] = f.GetValueOrDefault("kid", "") };
        var token = JwtAuth.Sign(f.GetValueOrDefault("algorithm") is { Length: > 0 } a ? a : "RS256", header, payload, "", false, f.GetValueOrDefault("private_key"));
        m.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
    }
}
