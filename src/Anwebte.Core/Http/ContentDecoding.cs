using System.IO.Compression;
using System.Text;

namespace Anwebte.Core.Http;

internal static class ContentDecoding
{
    static ContentDecoding() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Wraps the body stream in decoders for each Content-Encoding, applied in reverse order.</summary>
    public static Stream Decode(Stream raw, IEnumerable<string> encodings)
    {
        var s = raw;
        foreach (var enc in encodings.Reverse())
        {
            s = enc.Trim().ToLowerInvariant() switch
            {
                "gzip" or "x-gzip" => new GZipStream(s, CompressionMode.Decompress),
                "deflate" => new ZLibStream(s, CompressionMode.Decompress),
                "br" => new BrotliStream(s, CompressionMode.Decompress),
                _ => s,
            };
        }
        return s;
    }

    public static Encoding? CharsetOf(string? contentType)
    {
        if (contentType is null) return null;
        foreach (var part in contentType.Split(';').Skip(1))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim().Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                try { return Encoding.GetEncoding(kv[1].Trim().Trim('"')); }
                catch (ArgumentException) { return null; }
            }
        }
        return null;
    }

    static readonly string[] BinaryPrefixes = ["image/", "audio/", "video/", "font/"];
    static readonly string[] BinaryTypes =
    [
        "application/octet-stream", "application/pdf", "application/zip", "application/gzip", "application/x-protobuf",
        "application/grpc", "application/wasm", "application/x-tar", "application/vnd.ms-excel", "application/msword",
    ];

    /// <summary>Binary by declared type (except SVG), or by NUL bytes in the first bytes of an untyped body.</summary>
    public static bool LooksBinary(string? contentType, ReadOnlySpan<byte> head)
    {
        var ct = contentType?.Split(';')[0].Trim().ToLowerInvariant();
        if (ct is not null)
        {
            if (ct.Contains("svg") || ct.StartsWith("text/", StringComparison.Ordinal) || ct.Contains("json") || ct.Contains("xml")
                || ct.Contains("javascript") || ct.Contains("html") || ct.Contains("x-www-form-urlencoded")) return false;
            if (BinaryPrefixes.Any(p => ct.StartsWith(p, StringComparison.Ordinal)) || BinaryTypes.Contains(ct)) return true;
        }
        return head[..Math.Min(head.Length, 8000)].IndexOf((byte)0) >= 0;
    }
}
