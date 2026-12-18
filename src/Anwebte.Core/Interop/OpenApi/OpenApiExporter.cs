using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop.OpenApi;

/// <summary>
/// A collection as OpenAPI 3.1 (JSON): {{baseUrl}} as the server, folders as tags, requests as operations with their
/// parameters, bodies and saved examples, and auth as security schemes. Auth values (secrets or not) are never written.
/// </summary>
public static partial class OpenApiExporter
{
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Export(CollectionItem c, WorkspaceStore store)
    {
        var baseVar = c.Variables.FirstOrDefault(v => v.Key == "baseUrl")?.Value ?? "";
        var doc = new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject { ["title"] = c.Name, ["version"] = "1.0.0" },
        };
        if (c.Description.Length > 0) doc["info"]!["description"] = c.Description;
        if (baseVar.Length > 0 && !baseVar.Contains("{{")) doc["servers"] = new JsonArray(new JsonObject { ["url"] = baseVar });
        var schemes = new JsonObject();
        var paths = new JsonObject();
        var tags = new JsonArray();
        if (SchemeFor(c.Auth, schemes) is { } global) doc["security"] = new JsonArray(new JsonObject { [global] = new JsonArray() });

        void Walk(FolderItem folder, string? tag)
        {
            foreach (var child in folder.Children)
            {
                if (child is FolderItem f)
                {
                    var t = new JsonObject { ["name"] = f.Name };
                    if (f.Description.Length > 0) t["description"] = f.Description;
                    tags.Add(t);
                    Walk(f, tag ?? f.Name);
                }
                else if (child is RequestItem r && r.Spec.Kind is RequestKinds.Http) Add(r, tag);
            }
        }

        void Add(RequestItem r, string? tag)
        {
            var spec = r.Spec;
            var path = PathOf(spec.Url);
            var method = spec.Method.ToLowerInvariant();
            if (paths[path] is not JsonObject item) paths[path] = item = new JsonObject();
            if (item.ContainsKey(method)) return;
            var op = new JsonObject { ["summary"] = r.Name, ["operationId"] = Slug.From(r.Name).Replace('-', '_') };
            if (tag is not null) op["tags"] = new JsonArray(tag);
            if (spec.Description.Length > 0 && !spec.Description.StartsWith(OpenApiSync.RemovedNote, StringComparison.Ordinal)) op["description"] = spec.Description;
            var parameters = new JsonArray();
            foreach (var v in PathVariables().Matches(path).Select(m => m.Groups[1].Value))
            {
                var value = spec.PathVariables.FirstOrDefault(p => p.Key == v)?.Value ?? "";
                parameters.Add(Param(v, "path", value, required: true));
            }
            // Credentials stay out: secret-named parameters keep their name but no example; credential headers are left out.
            foreach (var p in spec.Params.Where(p => p.Key.Length > 0))
                parameters.Add(Param(p.Key, "query", Credentials.IsSecretName(p.Key) ? "" : p.Value, required: false));
            foreach (var h in spec.Headers.Where(h => h.Key.Length > 0 && !h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && !Credentials.IsCredentialHeader(h.Key)))
                parameters.Add(Param(h.Key, "header", h.Value, required: false));
            if (parameters.Count > 0) op["parameters"] = parameters;
            if (Body(spec.Body) is { } body) op["requestBody"] = body;
            var responses = new JsonObject();
            foreach (var e in store.Examples(r))
            {
                var code = e.Status.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (responses.ContainsKey(code)) continue;
                var resp = new JsonObject { ["description"] = e.Name };
                var type = e.Headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value.Split(';')[0].Trim()
                    ?? (e.Language == "json" ? "application/json" : "text/plain");
                if (e.Body.Length > 0) resp["content"] = new JsonObject { [type] = new JsonObject { ["example"] = Credentials.Redact(ExampleValue(e.Body, type), "string") } };
                responses[code] = resp;
            }
            if (responses.Count == 0) responses["200"] = new JsonObject { ["description"] = "OK" };
            op["responses"] = responses;
            if (spec.Auth.Type == "noauth") op["security"] = new JsonArray();
            else if (spec.Auth.Type != "inherit" && SchemeFor(spec.Auth, schemes) is { } own) op["security"] = new JsonArray(new JsonObject { [own] = new JsonArray() });
            item[method] = op;
        }

        Walk(c, null);
        if (tags.Count > 0) doc["tags"] = tags;
        doc["paths"] = paths;
        if (schemes.Count > 0) doc["components"] = new JsonObject { ["securitySchemes"] = schemes };
        return doc.ToJsonString(Pretty);
    }

    [GeneratedRegex(@"\{([^}/]+)\}")]
    private static partial Regex PathVariables();

    /// <summary>The URL's path: {{baseUrl}} (or the server) dropped, :name as {name}, query dropped.</summary>
    static string PathOf(string url)
    {
        var u = url.Trim();
        var q = u.IndexOf('?');
        if (q >= 0) u = u[..q];
        u = Regex.Replace(u, @"^\{\{[^}]+\}\}", "");
        if (Uri.TryCreate(u, UriKind.Absolute, out var abs) && abs.Scheme.StartsWith("http", StringComparison.Ordinal)) u = abs.AbsolutePath;
        u = Regex.Replace(u, @"\{\{([^}]+)\}\}", "{$1}");
        u = Regex.Replace(u, @"(?<=/):([A-Za-z_][A-Za-z0-9_]*)", "{$1}");
        return u.StartsWith('/') ? u : "/" + u;
    }

    static JsonObject Param(string name, string where, string value, bool required)
    {
        var p = new JsonObject { ["name"] = name, ["in"] = where, ["schema"] = new JsonObject { ["type"] = "string" } };
        if (required) p["required"] = true;
        // Values with variables are the user's (and may be secrets): not exported.
        if (value.Length > 0 && !value.Contains("{{")) p["example"] = value;
        return p;
    }

    static JsonNode ExampleValue(string body, string type)
    {
        if (type.Contains("json", StringComparison.OrdinalIgnoreCase))
            try { return JsonNode.Parse(body) ?? JsonValue.Create(body); } catch (JsonException) { }
        return JsonValue.Create(body);
    }

    static JsonObject? Body(RequestBody b)
    {
        JsonObject Content(string type, JsonObject media) => new() { ["content"] = new JsonObject { [type] = media } };
        JsonObject Props(IEnumerable<string> names, Func<string, bool>? binary = null)
        {
            var props = new JsonObject();
            foreach (var n in names.Distinct())
                props[n] = binary?.Invoke(n) == true ? new JsonObject { ["type"] = "string", ["format"] = "binary" } : new JsonObject { ["type"] = "string" };
            return new JsonObject { ["type"] = "object", ["properties"] = props };
        }
        switch (b.Mode)
        {
            case BodyMode.Raw when b.Raw.Trim().Length > 0:
                var type = b.Language switch { RawLanguage.Json => "application/json", RawLanguage.Xml => "application/xml", RawLanguage.Html => "text/html", _ => "text/plain" };
                return Content(type, new JsonObject { ["example"] = Credentials.Redact(ExampleValue(b.Raw, type), "string") });
            case BodyMode.UrlEncoded when b.UrlEncoded.Count > 0:
                return Content("application/x-www-form-urlencoded", new JsonObject { ["schema"] = Props(b.UrlEncoded.Select(r => r.Key)) });
            case BodyMode.FormData when b.FormData.Count > 0:
                var files = b.FormData.Where(r => r.Kind == FormRowKind.File).Select(r => r.Key).ToHashSet();
                return Content("multipart/form-data", new JsonObject { ["schema"] = Props(b.FormData.Select(r => r.Key), files.Contains) });
            case BodyMode.GraphQL:
                return Content("application/json", new JsonObject { ["schema"] = Props(["query", "variables", "operationName"]) });
            default:
                return null;
        }
    }

    /// <summary>The security scheme for an auth type (added to <paramref name="schemes"/>); its name, or null for none.</summary>
    static string? SchemeFor(AuthSpec a, JsonObject schemes)
    {
        (string Name, JsonObject Scheme)? s = a.Type switch
        {
            "bearer" => ("bearerAuth", new JsonObject { ["type"] = "http", ["scheme"] = "bearer" }),
            "basic" => ("basicAuth", new JsonObject { ["type"] = "http", ["scheme"] = "basic" }),
            "digest" => ("digestAuth", new JsonObject { ["type"] = "http", ["scheme"] = "digest" }),
            "apikey" => ("apiKey", new JsonObject
            {
                ["type"] = "apiKey", ["in"] = a.Fields.GetValueOrDefault("in") == "query" ? "query" : "header",
                ["name"] = a.Fields.GetValueOrDefault("key") is { Length: > 0 } k && !k.Contains("{{") ? k : "X-Api-Key",
            }),
            "oauth2" => ("oauth2", OAuth(a)),
            _ => null,
        };
        if (s is not { } x) return null;
        schemes[x.Name] = x.Scheme;
        return x.Name;
    }

    static JsonObject OAuth(AuthSpec a)
    {
        string F(string k) => a.Fields.GetValueOrDefault(k) is { } v && !v.Contains("{{") ? v : "";
        var flow = F("grant") switch { "client_credentials" => "clientCredentials", "password" => "password", "implicit" => "implicit", _ => "authorizationCode" };
        var f = new JsonObject { ["scopes"] = new JsonObject() };
        foreach (var scope in F("scope").Split(' ', StringSplitOptions.RemoveEmptyEntries)) f["scopes"]![scope] = scope;
        if (flow is "authorizationCode" or "implicit") f["authorizationUrl"] = F("auth_url");
        if (flow != "implicit") f["tokenUrl"] = F("access_token_url");
        return new JsonObject { ["type"] = "oauth2", ["flows"] = new JsonObject { [flow] = f } };
    }
}
