using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using static Anwebte.Core.Auth.SigningSupport;

namespace Anwebte.Core.Auth;

/// <summary>Signs a JWT (HS/RS/PS/ES 256/384/512) from a JSON payload and sends it as a bearer token or query parameter.</summary>
public sealed class JwtAuth : IAuthApplier
{
    public string Type => "jwt";
    public string Label => "JWT bearer";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("algorithm", "Algorithm", AuthFieldKind.Choice, "HS256",
            ["HS256", "HS384", "HS512", "RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"]),
        new("secret", "Secret (HS)", AuthFieldKind.Secret),
        new("secret_base64", "Secret is base64", AuthFieldKind.Bool, "false"),
        new("private_key", "Private key (PEM, RS/PS/ES)", AuthFieldKind.Secret),
        new("payload", "Payload (JSON)", AuthFieldKind.Multiline, "{}"),
        new("headers", "Extra header fields (JSON)", AuthFieldKind.Multiline, "{}"),
        new("add_to", "Add token to", AuthFieldKind.Choice, "header", ["header", "query"]),
        new("header_prefix", "Header prefix", AuthFieldKind.Text, "Bearer"),
        new("query_param_key", "Query parameter", AuthFieldKind.Text, "token"),
    ];

    public void Apply(HttpRequestMessage m, IReadOnlyDictionary<string, string> f)
    {
        var token = Sign(f.GetValueOrDefault("algorithm", "HS256"), Json(f.GetValueOrDefault("headers")), Json(f.GetValueOrDefault("payload")),
            f.GetValueOrDefault("secret", ""), f.GetValueOrDefault("secret_base64") == "true", f.GetValueOrDefault("private_key"));
        if (f.GetValueOrDefault("add_to") == "query") AddQuery(m, f.GetValueOrDefault("query_param_key") is { Length: > 0 } k ? k : "token", token);
        else m.Headers.TryAddWithoutValidation("Authorization", (f.GetValueOrDefault("header_prefix") is { } p ? p : "Bearer") + " " + token);
    }

    static JsonObject Json(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        try { return JsonNode.Parse(text) as JsonObject ?? throw new AuthException("The JWT payload must be a JSON object."); }
        catch (System.Text.Json.JsonException e) { throw new AuthException("The JWT payload is not valid JSON: " + e.Message, e); }
    }

    public static string Sign(string alg, JsonObject extraHeader, JsonObject payload, string secret, bool secretBase64, string? privateKeyPem)
    {
        var header = new JsonObject { ["alg"] = alg, ["typ"] = "JWT" };
        foreach (var (k, v) in extraHeader) header[k] = v?.DeepClone();
        var signingInput = Base64Url(Encoding.UTF8.GetBytes(header.ToJsonString())) + "." + Base64Url(Encoding.UTF8.GetBytes(payload.ToJsonString()));
        var data = Encoding.ASCII.GetBytes(signingInput);
        var hash = alg[2..] switch { "384" => HashAlgorithmName.SHA384, "512" => HashAlgorithmName.SHA512, _ => HashAlgorithmName.SHA256 };
        byte[] sig;
        switch (alg[..2])
        {
            case "HS":
                var key = secretBase64 ? Convert.FromBase64String(secret) : Encoding.UTF8.GetBytes(secret);
                sig = hash == HashAlgorithmName.SHA384 ? HMACSHA384.HashData(key, data) : hash == HashAlgorithmName.SHA512 ? HMACSHA512.HashData(key, data) : HMACSHA256.HashData(key, data);
                break;
            case "RS" or "PS":
                using (var rsa = RSA.Create())
                {
                    Import(rsa, privateKeyPem);
                    sig = rsa.SignData(data, hash, alg.StartsWith("PS") ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
                }
                break;
            case "ES":
                using (var ec = ECDsa.Create())
                {
                    Import(ec, privateKeyPem);
                    sig = ec.SignData(data, hash);
                }
                break;
            default: throw new AuthException($"Unsupported JWT algorithm {alg}.");
        }
        return signingInput + "." + Base64Url(sig);
    }

    static void Import(AsymmetricAlgorithm key, string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem)) throw new AuthException("This algorithm needs a private key (PEM).");
        try { key.ImportFromPem(pem); }
        catch (ArgumentException e) { throw new AuthException("The private key is not a valid PEM key for this algorithm.", e); }
    }
}
