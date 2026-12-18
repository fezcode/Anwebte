using System.Text.Json;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop;

/// <summary>
/// An Insomnia v4 export: workspaces become collections, request groups folders, requests requests; the base
/// environment becomes collection variables and sub-environments environments. {{ _.name }} becomes {{name}}. Auth
/// secrets and secret-looking environment values go to the vault; cookie jars are left out.
/// </summary>
public static partial class InsomniaImporter
{
    public static bool LooksLikeInsomnia(string text)
    {
        var t = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (!t.StartsWith('{')) return false;
        try
        {
            using var doc = JsonDocument.Parse(t);
            var r = doc.RootElement;
            return r.ValueKind == JsonValueKind.Object && r.TryGetProperty("_type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "export"
                && r.TryGetProperty("resources", out var res) && res.ValueKind == JsonValueKind.Array;
        }
        catch (JsonException) { return false; }
    }

    [GeneratedRegex(@"\{\{\s*(?:_\.)?([A-Za-z0-9_\-\.]+)\s*\}\}")]
    private static partial Regex Variable();

    static string V(string? s) => s is null ? "" : Variable().Replace(s, "{{$1}}");

    sealed record Res(string Id, string Type, string? Parent, JsonElement El);

    public static ImportReport Import(string text, WorkspaceStore store) => Credentials.Guard(() => ImportCore(text, store));

    static ImportReport ImportCore(string text, WorkspaceStore store)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException e) { throw new ImportException("The Insomnia export is not valid JSON: " + e.Message, e); }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Array)
                throw new ImportException("The Insomnia export has no resources.");
            // One resource per id: a repeated id (a malformed or hostile file) is ignored after the first.
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var all = resources.EnumerateArray()
                .Select(e => new Res(Str(e, "_id") ?? "", Str(e, "_type") ?? "", Str(e, "parentId"), e))
                .Where(r => r.Id.Length > 0 && seenIds.Add(r.Id)).ToList();
            var children = all.GroupBy(r => r.Parent ?? "").ToDictionary(g => g.Key, g => g.ToList());
            var report = new ImportReport();
            var workspaces = all.Where(r => r.Type == "workspace").ToList();
            if (workspaces.Count == 0) throw new ImportException("The Insomnia export has no workspace.");
            foreach (var w in workspaces)
            {
                var c = store.CreateCollection(Str(w.El, "name") ?? "Insomnia");
                report.Collections++;
                c.Description = Str(w.El, "description") ?? "";
                foreach (var env in children.GetValueOrDefault(w.Id, []).Where(r => r.Type == "environment"))
                {
                    // The base environment: collection variables. Its children: environments.
                    foreach (var v in Data(env.El, report)) c.Variables.Add(v);
                    foreach (var sub in children.GetValueOrDefault(env.Id, []).Where(r => r.Type == "environment"))
                    {
                        var e = store.CreateEnvironment(Str(sub.El, "name") ?? "Environment");
                        e.Variables.AddRange(Data(sub.El, report));
                        store.SaveEnvironment(e);
                        report.Environments++;
                    }
                }
                var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
                Fill(c, c, w.Id, children, store, report, new HashSet<string>(StringComparer.Ordinal) { w.Id }, secrets);
                store.SaveFolder(c);
                if (children.GetValueOrDefault(w.Id, []).Any(r => r.Type == "cookie_jar"))
                    report.Warnings.Add("Left out the cookie jar (session values).");
            }
            return report;
        }
    }

    static void Fill(CollectionItem collection, FolderItem folder, string parentId, Dictionary<string, List<Res>> children, WorkspaceStore store, ImportReport report,
        HashSet<string> visited, Dictionary<string, string> secrets)
    {
        var items = children.GetValueOrDefault(parentId, []).OrderBy(r => r.El.TryGetProperty("metaSortKey", out var k) && k.TryGetDouble(out var d) ? d : 0).ToList();
        foreach (var r in items)
        {
            // A group seen before (a parent loop) is not entered again.
            if (!visited.Add(r.Id)) continue;
            if (r.Type == "request_group")
            {
                var f = store.CreateFolder(folder, Str(r.El, "name") ?? "Folder");
                report.Folders++;
                f.Description = Str(r.El, "description") ?? "";
                if (r.El.TryGetProperty("authentication", out var fa) && Auth(fa, report) is { } folderAuth) f.Auth = folderAuth;
                store.SaveFolder(f);
                Fill(collection, f, r.Id, children, store, report, visited, secrets);
            }
            else if (r.Type == "request")
            {
                var spec = Request(r.El, report);
                Credentials.Sift(spec, collection, secrets, report);
                store.CreateRequest(folder, Str(r.El, "name") ?? "Request", spec);
                report.Requests++;
            }
            else if (r.Type is "grpc_request" or "websocket_request")
                report.Warnings.Add($"Left out \"{Str(r.El, "name")}\" ({r.Type.Replace('_', ' ')}).");
        }
    }

    static RequestSpec Request(JsonElement el, ImportReport report)
    {
        var spec = new RequestSpec
        {
            Method = (Str(el, "method") ?? "GET").ToUpperInvariant(),
            Url = V(Str(el, "url")),
            Description = Str(el, "description") ?? "",
        };
        foreach (var p in Array(el, "parameters"))
            spec.Params.Add(new KeyValueRow(V(Str(p, "name")), V(Str(p, "value")), !Bool(p, "disabled")));
        foreach (var h in Array(el, "headers"))
            spec.Headers.Add(new KeyValueRow(V(Str(h, "name")), V(Str(h, "value")), !Bool(h, "disabled")));
        if (el.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object)
        {
            var mime = Str(body, "mimeType") ?? "";
            if (Str(body, "text") is { } text)
                spec.Body = new RequestBody
                {
                    Mode = BodyMode.Raw, Raw = V(text),
                    Language = mime.Contains("json") ? RawLanguage.Json : mime.Contains("xml") ? RawLanguage.Xml : mime.Contains("html") ? RawLanguage.Html : RawLanguage.Text,
                };
            else if (mime == "application/x-www-form-urlencoded")
                spec.Body = new RequestBody { Mode = BodyMode.UrlEncoded, UrlEncoded = Array(body, "params").Select(p => new KeyValueRow(V(Str(p, "name")), V(Str(p, "value")), !Bool(p, "disabled"))).ToList() };
            else if (mime == "multipart/form-data")
                spec.Body = new RequestBody
                {
                    Mode = BodyMode.FormData,
                    // A file row names a file on the exporting machine: kept empty, to pick again (never uploaded from an imported path).
                    FormData = Array(body, "params").Select(p => Str(p, "type") == "file"
                        ? new FormRow(V(Str(p, "name")), "", FormRowKind.File, !Bool(p, "disabled"))
                        : new FormRow(V(Str(p, "name")), V(Str(p, "value")), FormRowKind.Text, !Bool(p, "disabled"))).ToList(),
                };
        }
        if (el.TryGetProperty("authentication", out var auth) && Auth(auth, report) is { } a) spec.Auth = a;
        return spec;
    }

    static AuthSpec? Auth(JsonElement a, ImportReport report)
    {
        if (a.ValueKind != JsonValueKind.Object || Str(a, "type") is not { } type || Bool(a, "disabled")) return null;
        var spec = new AuthSpec();
        void Set(string field, string? value)
        {
            var v = V(value);
            spec.Fields[field] = v;
            if (v.Length > 0 && Storage.RequestFileCodec.IsVaulted(field, v)) report.SecretsMoved++;
        }
        switch (type)
        {
            case "bearer": spec.Type = "bearer"; Set("token", Str(a, "token")); break;
            case "basic": spec.Type = "basic"; Set("username", Str(a, "username")); Set("password", Str(a, "password")); break;
            case "digest": spec.Type = "digest"; Set("username", Str(a, "username")); Set("password", Str(a, "password")); break;
            case "ntlm": spec.Type = "ntlm"; Set("username", Str(a, "username")); Set("password", Str(a, "password")); break;
            case "apikey":
                spec.Type = "apikey"; Set("key", Str(a, "key")); Set("value", Str(a, "value"));
                spec.Fields["in"] = Str(a, "addTo") == "queryParams" ? "query" : "header";
                break;
            case "oauth2":
                spec.Type = "oauth2";
                spec.Fields["grant"] = Str(a, "grantType") switch { "client_credentials" => "client_credentials", "password" => "password", "implicit" => "implicit", _ => "authorization_code" };
                Set("auth_url", Str(a, "authorizationUrl")); Set("access_token_url", Str(a, "accessTokenUrl"));
                Set("client_id", Str(a, "clientId")); Set("client_secret", Str(a, "clientSecret")); Set("scope", Str(a, "scope"));
                break;
            default:
                report.Warnings.Add($"Left out a {type} authentication (not mapped).");
                return null;
        }
        return spec;
    }

    static IEnumerable<VariableDef> Data(JsonElement env, ImportReport report)
    {
        if (!env.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) yield break;
        foreach (var p in data.EnumerateObject())
        {
            var value = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.GetRawText();
            var secret = Credentials.IsSecretName(p.Name);
            if (secret && value.Length > 0) report.SecretsMoved++;
            yield return new VariableDef(p.Name, V(value), secret);
        }
    }

    static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Bool(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
}
