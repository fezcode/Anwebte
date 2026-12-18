using System.Text.Json;
using Anwebte.Core.Model;

namespace Anwebte.Core.Paste;

/// <summary>Reads one request out of pasted HAR: a whole log (its first entry), one entry, or one request object.</summary>
public static class HarParser
{
    /// <summary>Headers the client computes itself, or HTTP/2 pseudo-headers; never copied into the request.</summary>
    static readonly HashSet<string> Computed = new(StringComparer.OrdinalIgnoreCase) { "content-length", "host", "connection", "accept-encoding" };

    public static (RequestSpec Spec, int Entries)? Parse(string text)
    {
        var t = text.TrimStart();
        if (!t.StartsWith('{')) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var entries = 1;
            if (root.TryGetProperty("log", out var log) && log.TryGetProperty("entries", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                entries = list.GetArrayLength();
                if (entries == 0) return null;
                root = list[0];
            }
            if (root.TryGetProperty("request", out var req) && req.ValueKind == JsonValueKind.Object) root = req;
            return ParseRequest(root) is { } spec ? (spec, entries) : null;
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>One HAR request object as a request (null when it has no method or absolute URL).</summary>
    public static RequestSpec? ParseRequest(JsonElement root)
    {
        try
        {
            if (Str(root, "method") is not { Length: > 0 } method || Str(root, "url") is not { Length: > 0 } url) return null;
            if (!Uri.TryCreate(url, UriKind.Absolute, out _)) return null;

            var spec = new RequestSpec { Method = method.ToUpperInvariant(), Url = url, Params = CurlParser.QueryRows(url) };
            var cookieHeader = false;
            if (root.TryGetProperty("headers", out var headers) && headers.ValueKind == JsonValueKind.Array)
                foreach (var h in headers.EnumerateArray())
                {
                    var name = Str(h, "name") ?? "";
                    if (name.Length == 0 || name.StartsWith(':') || Computed.Contains(name)) continue;
                    if (name.Equals("cookie", StringComparison.OrdinalIgnoreCase)) cookieHeader = true;
                    spec.Headers.Add(new KeyValueRow(name, Str(h, "value") ?? ""));
                }
            // Some tools list cookies only in the cookies array.
            if (!cookieHeader && root.TryGetProperty("cookies", out var cookies) && cookies.ValueKind == JsonValueKind.Array && cookies.GetArrayLength() > 0)
                spec.Headers.Add(new KeyValueRow("Cookie", string.Join("; ", cookies.EnumerateArray().Select(c => $"{Str(c, "name")}={Str(c, "value")}"))));

            if (root.TryGetProperty("postData", out var post) && post.ValueKind == JsonValueKind.Object)
            {
                var mime = Str(post, "mimeType") ?? "";
                if (Str(post, "text") is { Length: > 0 } body) CurlParser.ApplyBody(spec, mime, body);
                else if (post.TryGetProperty("params", out var ps) && ps.ValueKind == JsonValueKind.Array)
                {
                    var rows = ps.EnumerateArray().Select(p => (Name: Str(p, "name") ?? "", Value: Str(p, "value") ?? "", File: Str(p, "fileName"))).ToList();
                    if (mime.Contains("multipart", StringComparison.OrdinalIgnoreCase))
                    {
                        spec.Body.Mode = BodyMode.FormData;
                        spec.Body.FormData = rows.Select(r => r.File is { Length: > 0 } f ? new FormRow(r.Name, f, FormRowKind.File) : new FormRow(r.Name, r.Value)).ToList();
                    }
                    else
                    {
                        spec.Body.Mode = BodyMode.UrlEncoded;
                        spec.Body.UrlEncoded = rows.Select(r => new KeyValueRow(r.Name, r.Value)).ToList();
                    }
                }
            }
            spec.Name = CurlParser.NameFor(spec.Method, url);
            return spec;
        }
        catch (InvalidOperationException) { return null; }
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
