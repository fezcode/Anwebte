using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Anwebte.Core.Auth;

/// <summary>HTTP Digest (RFC 7616): waits for the server's challenge, then answers it once.</summary>
public sealed partial class DigestAuth : IAuthApplier, IAuthHandshake
{
    public string Type => "digest";
    public string Label => "Digest auth";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("username", "Username", AuthFieldKind.Text),
        new("password", "Password", AuthFieldKind.Secret),
        new("realm", "Realm", AuthFieldKind.Text, Hint: "Filled from the server's challenge when empty"),
        new("nonce", "Nonce", AuthFieldKind.Text, Hint: "Filled from the server's challenge when empty"),
        new("algorithm", "Algorithm", AuthFieldKind.Choice, "MD5", ["MD5", "MD5-sess", "SHA-256", "SHA-256-sess"]),
        new("qop", "qop", AuthFieldKind.Text, "auth"),
        new("opaque", "Opaque", AuthFieldKind.Text),
        new("disable_retry", "Send without waiting for a challenge", AuthFieldKind.Bool, "false"),
    ];

    [GeneratedRegex("(\\w+)=(?:\"([^\"]*)\"|([^,\\s]*))")]
    private static partial Regex Param();

    public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> f)
    {
        if (f.GetValueOrDefault("disable_retry") != "true" || string.IsNullOrEmpty(f.GetValueOrDefault("nonce"))) return;
        message.Headers.TryAddWithoutValidation("Authorization", Header(message, f, new Dictionary<string, string>()));
    }

    public Task<HttpRequestMessage?> OnResponseAsync(HttpRequestMessage sent, HttpResponseMessage response, IReadOnlyDictionary<string, string> f, CancellationToken ct)
    {
        var challenge = response.Headers.WwwAuthenticate.FirstOrDefault(h => h.Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase));
        if (challenge?.Parameter is null) return Task.FromResult<HttpRequestMessage?>(null);
        var p = Param().Matches(challenge.Parameter).ToDictionary(m => m.Groups[1].Value.ToLowerInvariant(),
            m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
        var retry = new HttpRequestMessage(sent.Method, sent.RequestUri);
        retry.Headers.TryAddWithoutValidation("Authorization", Header(sent, f, p));
        return Task.FromResult<HttpRequestMessage?>(retry);
    }

    static string Header(HttpRequestMessage msg, IReadOnlyDictionary<string, string> f, IReadOnlyDictionary<string, string> challenge)
    {
        string Pick(string key, string fallback = "") =>
            challenge.TryGetValue(key, out var c) && c.Length > 0 ? c : f.GetValueOrDefault(key) is { Length: > 0 } v ? v : fallback;
        var qop = Pick("qop", "auth").Split(',').Select(q => q.Trim()).FirstOrDefault(q => q == "auth") ?? "";
        var cnonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        return BuildHeader(f.GetValueOrDefault("username", ""), f.GetValueOrDefault("password", ""), msg.Method.Method,
            msg.RequestUri!.PathAndQuery, Pick("realm"), Pick("nonce"), qop, Pick("algorithm", "MD5"), cnonce, 1, Pick("opaque"));
    }

    public static string BuildHeader(string user, string password, string method, string uri, string realm, string nonce,
        string qop, string algorithm, string cnonce, int nc, string opaque)
    {
        var sha = algorithm.StartsWith("SHA-256", StringComparison.OrdinalIgnoreCase);
        string H(string s) => Convert.ToHexString(sha ? SHA256.HashData(Encoding.UTF8.GetBytes(s)) : MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
        var ncText = nc.ToString("x8");
        var ha1 = H($"{user}:{realm}:{password}");
        if (algorithm.EndsWith("-sess", StringComparison.OrdinalIgnoreCase)) ha1 = H($"{ha1}:{nonce}:{cnonce}");
        var ha2 = H($"{method}:{uri}");
        var response = qop.Length > 0 ? H($"{ha1}:{nonce}:{ncText}:{cnonce}:{qop}:{ha2}") : H($"{ha1}:{nonce}:{ha2}");
        var sb = new StringBuilder($"Digest username=\"{user}\", realm=\"{realm}\", nonce=\"{nonce}\", uri=\"{uri}\", algorithm={algorithm}, response=\"{response}\"");
        if (qop.Length > 0) sb.Append($", qop={qop}, nc={ncText}, cnonce=\"{cnonce}\"");
        if (opaque.Length > 0) sb.Append($", opaque=\"{opaque}\"");
        return sb.ToString();
    }
}
