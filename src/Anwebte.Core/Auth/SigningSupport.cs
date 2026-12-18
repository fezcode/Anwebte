using System.Security.Cryptography;
using System.Text;

namespace Anwebte.Core.Auth;

internal static class SigningSupport
{
    public static byte[] Body(HttpRequestMessage m) =>
        m.Content is null ? [] : m.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();

    public static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    public static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Hmac256(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    public static void AddQuery(HttpRequestMessage m, string key, string value)
    {
        var uri = m.RequestUri!.OriginalString;
        m.RequestUri = new Uri(uri + (uri.Contains('?') ? "&" : "?") + Uri.EscapeDataString(key) + "=" + Uri.EscapeDataString(value));
    }
}
