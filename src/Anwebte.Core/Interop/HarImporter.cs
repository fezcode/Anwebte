using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Paste;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop;

/// <summary>
/// A HAR file (browser or proxy recording) as a collection: a request per entry, in order, with its response as a
/// saved example. Credentials never reach a file: Bearer and Basic become the request's auth (vaulted), cookies and
/// other credential headers become secret collection variables. Static assets are left out unless asked for.
/// </summary>
public static partial class HarImporter
{
    public static bool LooksLikeHar(string text)
    {
        var t = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (!t.StartsWith('{')) return false;
        try
        {
            using var doc = JsonDocument.Parse(t);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("log", out var log)
                && log.ValueKind == JsonValueKind.Object && log.TryGetProperty("entries", out var e) && e.ValueKind == JsonValueKind.Array;
        }
        catch (JsonException) { return false; }
    }

    static readonly string[] AssetTypes = ["image/", "font/", "text/css", "application/javascript", "text/javascript", "application/x-javascript", "video/", "audio/"];
    static readonly string[] AssetExtensions = [".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico", ".webp", ".css", ".js", ".mjs", ".woff", ".woff2", ".ttf", ".map"];

    public static ImportReport Import(string text, WorkspaceStore store, string name, bool includeAssets = false) =>
        Credentials.Guard(() => ImportCore(text, store, name, includeAssets));

    static ImportReport ImportCore(string text, WorkspaceStore store, string name, bool includeAssets)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException e) { throw new ImportException("The HAR file is not valid JSON: " + e.Message, e); }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("log", out var log) || !log.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                throw new ImportException("This is not a HAR file (no log.entries).");
            var report = new ImportReport();
            var collection = store.CreateCollection(name.Length > 0 ? name : "Recording");
            report.Collections++;
            var secrets = new Dictionary<string, string>(StringComparer.Ordinal);   // value -> variable name
            var skipped = 0;
            var created = new List<(RequestItem Item, ExampleSpec? Example)>();
            foreach (var entry in entries.EnumerateArray())
            {
                if (!entry.TryGetProperty("request", out var req) || HarParser.ParseRequest(req) is not { } spec) continue;
                var response = entry.TryGetProperty("response", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
                if (!includeAssets && IsAsset(spec.Url, response)) { skipped++; continue; }
                // A file row names a file on the recording machine: never kept (it would be uploaded on send).
                if (spec.Body.FormData.Any(f => f.Kind == FormRowKind.File && f.Value.Length > 0))
                {
                    report.Warnings.Add($"Cleared the file fields of {spec.Method} {spec.Url}: pick the files again.");
                    spec.Body.FormData = spec.Body.FormData.Select(f => f.Kind == FormRowKind.File ? f with { Value = "" } : f).ToList();
                }
                Credentials.Sift(spec, collection, secrets, report);
                var item = store.CreateRequest(collection, spec.Name.Length > 0 ? spec.Name : spec.Method + " " + spec.Url, spec);
                report.Requests++;
                if (response.ValueKind == JsonValueKind.Object && Example(response) is { } example) { store.SaveExample(item, example); report.Examples++; }
            }
            if (secrets.Count > 0) store.SaveFolder(collection);
            if (skipped > 0) report.Warnings.Add($"Left out {skipped} static asset request{(skipped == 1 ? "" : "s")} (images, scripts, styles, fonts).");
            return report;
        }
    }

    static bool IsAsset(string url, JsonElement response)
    {
        var mime = response.ValueKind == JsonValueKind.Object && response.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Object
            && c.TryGetProperty("mimeType", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
        if (AssetTypes.Any(t => mime.StartsWith(t, StringComparison.OrdinalIgnoreCase))) return true;
        var path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;
        return AssetExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    static ExampleSpec? Example(JsonElement response)
    {
        static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var status = response.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var code) ? code : 0;
        if (status <= 0) return null;
        var headers = new List<KeyValueRow>();
        if (response.TryGetProperty("headers", out var hs) && hs.ValueKind == JsonValueKind.Array)
            foreach (var h in hs.EnumerateArray())
            {
                var n = Str(h, "name") ?? "";
                // Credentials a server sent (cookies, tokens) are not kept in a file.
                if (n.Length == 0 || Credentials.IsCredentialHeader(n)) continue;
                headers.Add(new KeyValueRow(n, Str(h, "value") ?? ""));
            }
        var body = "";
        var mime = "";
        if (response.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object)
        {
            mime = Str(content, "mimeType") ?? "";
            var encoded = Str(content, "encoding") == "base64";
            if (!encoded) body = Str(content, "text") ?? "";
            if (mime.Contains("json", StringComparison.OrdinalIgnoreCase)) body = Credentials.RedactJson(body);
        }
        var reason = Str(response, "statusText") ?? "";
        return new ExampleSpec
        {
            Name = $"{status} {reason}".Trim(),
            Status = status,
            Reason = reason,
            Headers = headers,
            Body = body,
            Language = mime.Contains("json", StringComparison.OrdinalIgnoreCase) ? "json" : mime.Contains("xml", StringComparison.OrdinalIgnoreCase) ? "xml" : mime.Contains("html") ? "html" : "text",
        };
    }
}
