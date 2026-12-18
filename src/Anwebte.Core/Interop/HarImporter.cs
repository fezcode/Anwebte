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

    [GeneratedRegex(@"(secret|password|passwd|token|api[_-]?key|apikey|private|credential|session|auth)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretHeader();

    static readonly string[] AssetTypes = ["image/", "font/", "text/css", "application/javascript", "text/javascript", "application/x-javascript", "video/", "audio/"];
    static readonly string[] AssetExtensions = [".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico", ".webp", ".css", ".js", ".mjs", ".woff", ".woff2", ".ttf", ".map"];

    public static ImportReport Import(string text, WorkspaceStore store, string name, bool includeAssets = false)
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
                Sift(spec, collection, secrets, report);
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
        var mime = response.ValueKind == JsonValueKind.Object && response.TryGetProperty("content", out var c) && c.TryGetProperty("mimeType", out var m) ? m.GetString() ?? "" : "";
        if (AssetTypes.Any(t => mime.StartsWith(t, StringComparison.OrdinalIgnoreCase))) return true;
        var path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;
        return AssetExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Moves credentials out of the request: auth (vaulted) or secret collection variables, never literal in a file.</summary>
    static void Sift(RequestSpec spec, CollectionItem collection, Dictionary<string, string> secrets, ImportReport report)
    {
        var kept = new List<KeyValueRow>();
        foreach (var h in spec.Headers)
        {
            if (h.Value.Contains("{{", StringComparison.Ordinal)) { kept.Add(h); continue; }
            if (h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                var value = h.Value.Trim();
                if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    spec.Auth = new AuthSpec { Type = "bearer" };
                    spec.Auth.Fields["token"] = value[7..].Trim();
                    report.SecretsMoved++;
                    continue;
                }
                if (value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) && Decode(value[6..].Trim()) is { } pair)
                {
                    var colon = pair.IndexOf(':');
                    spec.Auth = new AuthSpec { Type = "basic" };
                    spec.Auth.Fields["username"] = colon < 0 ? pair : pair[..colon];
                    spec.Auth.Fields["password"] = colon < 0 ? "" : pair[(colon + 1)..];
                    report.SecretsMoved++;
                    continue;
                }
            }
            if (h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
                || h.Key.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) || SecretHeader().IsMatch(h.Key))
            {
                kept.Add(h with { Value = "{{" + VariableFor(h.Key, h.Value, collection, secrets, report) + "}}" });
                continue;
            }
            kept.Add(h);
        }
        spec.Headers = kept;
    }

    static string VariableFor(string header, string value, CollectionItem collection, Dictionary<string, string> secrets, ImportReport report)
    {
        if (secrets.TryGetValue(value, out var known)) return known;
        var baseName = Slug.From(header).Replace('-', '_');
        var name = baseName;
        for (var i = 2; collection.Variables.Any(v => v.Key == name); i++) name = $"{baseName}_{i}";
        collection.Variables.Add(new VariableDef(name, value, Secret: true));
        secrets[value] = name;
        report.SecretsMoved++;
        return name;
    }

    static string? Decode(string b64)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
        catch (FormatException) { return null; }
    }

    static ExampleSpec? Example(JsonElement response)
    {
        var status = response.TryGetProperty("status", out var s) && s.TryGetInt32(out var code) ? code : 0;
        if (status <= 0) return null;
        var headers = new List<KeyValueRow>();
        if (response.TryGetProperty("headers", out var hs) && hs.ValueKind == JsonValueKind.Array)
            foreach (var h in hs.EnumerateArray())
            {
                var n = h.TryGetProperty("name", out var hn) ? hn.GetString() ?? "" : "";
                // Cookies a server set are session values: not kept in a file.
                if (n.Length == 0 || n.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) continue;
                headers.Add(new KeyValueRow(n, h.TryGetProperty("value", out var hv) ? hv.GetString() ?? "" : ""));
            }
        var body = "";
        var mime = "";
        if (response.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object)
        {
            mime = content.TryGetProperty("mimeType", out var m) ? m.GetString() ?? "" : "";
            var encoded = content.TryGetProperty("encoding", out var enc) && enc.GetString() == "base64";
            if (!encoded && content.TryGetProperty("text", out var t)) body = t.GetString() ?? "";
        }
        return new ExampleSpec
        {
            Name = $"{status} {(response.TryGetProperty("statusText", out var st) ? st.GetString() : "")}".Trim(),
            Status = status,
            Reason = response.TryGetProperty("statusText", out var reason) ? reason.GetString() ?? "" : "",
            Headers = headers,
            Body = body,
            Language = mime.Contains("json", StringComparison.OrdinalIgnoreCase) ? "json" : mime.Contains("xml", StringComparison.OrdinalIgnoreCase) ? "xml" : mime.Contains("html") ? "html" : "text",
        };
    }
}
