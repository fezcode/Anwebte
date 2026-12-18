using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using static Anwebte.Core.Auth.SigningSupport;

namespace Anwebte.Core.Auth;

/// <summary>AWS Signature Version 4 over the exact bytes being sent.</summary>
public sealed class AwsSigV4Auth : IAuthApplier
{
    public string Type => "awsv4";
    public string Label => "AWS Signature v4";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("access_key", "Access key", AuthFieldKind.Text),
        new("secret_key", "Secret key", AuthFieldKind.Secret),
        new("session_token", "Session token", AuthFieldKind.Secret),
        new("region", "Region", AuthFieldKind.Text, "us-east-1"),
        new("service", "Service", AuthFieldKind.Text, "execute-api"),
        new("timestamp", "Timestamp", AuthFieldKind.Text, Hint: "Empty: now (yyyyMMddTHHmmssZ)"),
    ];

    public static string CanonicalPath(string absolutePath, string service)
    {
        // Every service but S3 encodes each segment twice (AWS docs, botocore); S3 once.
        var path = string.Join("/", absolutePath.Split('/').Select(seg =>
        {
            var once = Uri.EscapeDataString(Uri.UnescapeDataString(seg));
            return service == "s3" ? once : Uri.EscapeDataString(once);
        }));
        return path.Length == 0 ? "/" : path;
    }

    public void Apply(HttpRequestMessage m, IReadOnlyDictionary<string, string> f)
    {
        var amzDate = f.GetValueOrDefault("timestamp") is { Length: > 0 } ts ? ts : DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var date = amzDate[..8];
        var region = f.GetValueOrDefault("region") is { Length: > 0 } r ? r : "us-east-1";
        var service = f.GetValueOrDefault("service") is { Length: > 0 } s ? s : "execute-api";
        var uri = m.RequestUri!;
        var payloadHash = Hex(SHA256.HashData(Body(m)));

        m.Headers.Remove("X-Amz-Date");
        m.Headers.TryAddWithoutValidation("X-Amz-Date", amzDate);
        if (f.GetValueOrDefault("session_token") is { Length: > 0 } token) m.Headers.TryAddWithoutValidation("X-Amz-Security-Token", token);
        if (service == "s3") m.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);

        var signed = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["host"] = uri.IsDefaultPort ? uri.Host : uri.Authority };
        foreach (var h in m.Headers.Where(h => h.Key.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase)))
            signed[h.Key.ToLowerInvariant()] = string.Join(",", h.Value).Trim();
        if (m.Content?.Headers.ContentType is { } ct) signed["content-type"] = ct.ToString();
        var signedHeaders = string.Join(";", signed.Keys);
        var canonicalHeaders = string.Concat(signed.Select(h => $"{h.Key}:{h.Value}\n"));

        var path = CanonicalPath(uri.AbsolutePath, service);
        var query = string.Join("&", uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Select(p => (K: Uri.EscapeDataString(Uri.UnescapeDataString(p[0])), V: Uri.EscapeDataString(Uri.UnescapeDataString(p.Length > 1 ? p[1] : ""))))
            .OrderBy(p => p.K, StringComparer.Ordinal).ThenBy(p => p.V, StringComparer.Ordinal).Select(p => p.K + "=" + p.V));

        var canonical = $"{m.Method.Method}\n{path}\n{query}\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
        var scope = $"{date}/{region}/{service}/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var key = Hmac256(Hmac256(Hmac256(Hmac256(Encoding.UTF8.GetBytes("AWS4" + f.GetValueOrDefault("secret_key", "")), date), region), service), "aws4_request");
        var signature = Hex(Hmac256(key, toSign));
        m.Headers.Remove("Authorization");
        m.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={f.GetValueOrDefault("access_key", "")}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
    }
}
