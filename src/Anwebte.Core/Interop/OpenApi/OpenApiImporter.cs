using System.Text.Json;
using System.Text.Json.Nodes;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop.OpenApi;

/// <summary>
/// OpenAPI 3.x and Swagger 2.0 to a collection: a folder per tag, a request per operation (URL on {{baseUrl}} with path
/// variables, query and header parameters, a sample body, auth from the security schemes) and its responses as examples.
/// </summary>
public static class OpenApiImporter
{
    static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One operation as the document describes it.</summary>
    public sealed record GeneratedOperation(string? Tag, string Name, RequestSpec Spec, IReadOnlyList<ExampleSpec> Examples);

    public sealed record GeneratedApi(string Name, string Description, string BaseUrl, AuthSpec? Auth,
        IReadOnlyDictionary<string, string> TagDescriptions, IReadOnlyList<GeneratedOperation> Operations, IReadOnlyList<string> Notes);

    public static GeneratedApi Generate(OpenApiDocument doc) => Credentials.Guard(() => GenerateCore(doc));

    static GeneratedApi GenerateCore(OpenApiDocument doc)
    {
        var root = doc.Root;
        if (!doc.IsOpenApi3 && !doc.IsSwagger2) throw new ImportException("This is not an OpenAPI 3 or Swagger 2.0 document.");
        var info = root["info"] as JsonObject;
        var globalSecurity = root["security"] as JsonArray;
        var tags = (root["tags"] as JsonArray)?.OfType<JsonObject>()
            .Where(t => Str(t["name"]) is not null).GroupBy(t => Str(t["name"])!).ToDictionary(g => g.Key, g => Str(g.First()["description"]) ?? "") ?? [];
        var operations = new List<GeneratedOperation>();
        foreach (var (path, pathNode) in root["paths"] as JsonObject ?? [])
        {
            var (pathTarget, pathDoc) = DerefIn(doc, pathNode);
            if (pathTarget is not JsonObject pathItem) continue;
            var shared = pathItem["parameters"] as JsonArray;
            foreach (var method in Methods)
            {
                if (pathItem[method] is not JsonObject op) continue;
                var tag = (op["tags"] as JsonArray)?.Select(Str).FirstOrDefault(t => t is not null);
                var name = Str(op["summary"]) ?? Str(op["operationId"]) ?? $"{method.ToUpperInvariant()} {path}";
                operations.Add(new GeneratedOperation(tag, name, Request(doc, pathDoc, method, path, op, shared, globalSecurity), Examples(pathDoc, op).ToList()));
            }
        }
        return new GeneratedApi(Str(info?["title"]) ?? "API", Str(info?["description"]) ?? "", BaseUrl(doc), AuthFor(doc, globalSecurity), tags, operations, doc.Notes.ToList());
    }

    /// <param name="source">Where the document was read from, kept as the collection's link (workspace-relative when inside it).</param>
    public static ImportReport Import(OpenApiDocument doc, WorkspaceStore store, string? source = null)
    {
        var api = Generate(doc);
        var report = new ImportReport();
        var collection = store.CreateCollection(api.Name);
        report.Collections++;
        collection.Description = api.Description;
        collection.Variables.Add(new VariableDef("baseUrl", api.BaseUrl));
        if (api.Auth is { } auth) collection.Auth = auth;
        if (source is not null) collection.OpenApi = OpenApiSync.LinkFor(store, source);
        store.SaveFolder(collection);
        var prints = new Dictionary<string, OpenApiSync.Fingerprint>();
        foreach (var op in api.Operations)
        {
            var folder = OpenApiSync.FolderFor(store, collection, op.Tag, api.TagDescriptions, report);
            var item = store.CreateRequest(folder, op.Name, op.Spec);
            report.Requests++;
            foreach (var example in op.Examples) { store.SaveExample(item, example); report.Examples++; }
            prints[op.Spec.Operation] = OpenApiSync.Fingerprint.Of(op.Spec);
        }
        OpenApiSync.WriteFingerprints(store, collection, prints);
        report.Warnings.AddRange(api.Notes);
        return report;
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static JsonNode? Deref(OpenApiDocument doc, JsonNode? node) => DerefIn(doc, node).Node;

    /// <summary>Follows $refs, returning the target and the file it lives in (its own refs resolve from there).</summary>
    static (JsonNode? Node, OpenApiDocument Doc) DerefIn(OpenApiDocument doc, JsonNode? node)
    {
        for (var i = 0; i < 16 && node is JsonObject o && Str(o["$ref"]) is { } r; i++) (node, doc) = doc.Resolve(r);
        return (node, doc);
    }

    static string BaseUrl(OpenApiDocument doc)
    {
        var root = doc.Root;
        if (doc.IsSwagger2)
        {
            var scheme = (root["schemes"] as JsonArray)?.Select(Str).FirstOrDefault(s => s is not null) ?? "https";
            var host = Str(root["host"]) ?? "localhost";
            return $"{scheme}://{host}{Str(root["basePath"])?.TrimEnd('/') ?? ""}";
        }
        if ((root["servers"] as JsonArray)?.FirstOrDefault() is not JsonObject server) return "http://localhost";
        var url = Str(server["url"]) ?? "";
        foreach (var (k, v) in server["variables"] as JsonObject ?? [])
            url = url.Replace("{" + k + "}", Str((v as JsonObject)?["default"]) ?? "");
        return url.TrimEnd('/');
    }

    /// <param name="main">The document whose security schemes apply.</param>
    /// <param name="doc">The file the operation lives in (its refs resolve from there).</param>
    static RequestSpec Request(OpenApiDocument main, OpenApiDocument doc, string method, string path, JsonObject op, JsonArray? shared, JsonArray? globalSecurity)
    {
        var spec = new RequestSpec
        {
            Method = method.ToUpperInvariant(),
            Url = "{{baseUrl}}" + System.Text.RegularExpressions.Regex.Replace(path, @"\{([^}/]+)\}", ":$1"),
            Description = string.Join("\n\n", new[] { Str(op["summary"]) is { } s && Str(op["description"]) is null ? null : Str(op["description"]) }.Where(x => x is not null)!),
            Operation = $"{method.ToUpperInvariant()} {path}",
        };
        // Operation parameters override the path's (same name and place).
        var parameters = new Dictionary<(string, string), (JsonObject Node, OpenApiDocument Doc)>();
        foreach (var p in (shared ?? []).Concat(op["parameters"] as JsonArray ?? []))
            if (DerefIn(doc, p) is (JsonObject po, var pd) && Str(po["name"]) is { } n && Str(po["in"]) is { } where) parameters[(n, where)] = (po, pd);
        var form = new List<JsonObject>();
        foreach (var ((name, where), (p, pdoc)) in parameters)
        {
            var value = ValueOf(pdoc, p);
            switch (where)
            {
                case "path": spec.PathVariables.Add(new KeyValueRow(name, value)); break;
                case "query": spec.Params.Add(new KeyValueRow(name, value, Required(p) || value.Length > 0)); break;
                case "header": spec.Headers.Add(new KeyValueRow(name, value)); break;
                case "body":
                    spec.Body = new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = Json(SchemaSample.For(pdoc, p["schema"])) };
                    break;
                case "formData": form.Add(p); break;
            }
        }
        if (form.Count > 0)
        {
            var multipart = (op["consumes"] as JsonArray)?.Select(Str).Contains("multipart/form-data") == true || form.Any(f => Str(f["type"]) == "file");
            spec.Body = multipart
                ? new RequestBody { Mode = BodyMode.FormData, FormData = form.Select(f => new FormRow(Str(f["name"])!, Str(f["type"]) == "file" ? "" : ValueOf(doc, f), Str(f["type"]) == "file" ? FormRowKind.File : FormRowKind.Text)).ToList() }
                : new RequestBody { Mode = BodyMode.UrlEncoded, UrlEncoded = form.Select(f => new KeyValueRow(Str(f["name"])!, ValueOf(doc, f))).ToList() };
        }
        if (DerefIn(doc, op["requestBody"]) is (JsonObject body, var bodyDoc) && body["content"] is JsonObject content) spec.Body = BodyFrom(bodyDoc, content);

        // security: [] on the operation means none; a different requirement than the document's gets its own auth.
        if (op["security"] is JsonArray security)
        {
            if (security.Count == 0) spec.Auth = new AuthSpec { Type = "noauth" };
            else if (globalSecurity is null || security.ToJsonString() != globalSecurity.ToJsonString())
                spec.Auth = AuthFor(main, security) ?? spec.Auth;
        }
        return spec;
    }

    static bool Required(JsonObject p) => p["required"] is JsonValue v && v.TryGetValue<bool>(out var r) && r;

    static string ValueOf(OpenApiDocument doc, JsonObject p)
    {
        var node = p["example"]
            ?? (p["examples"] as JsonObject)?.Select(e => (Deref(doc, e.Value) as JsonObject)?["value"]).FirstOrDefault(v => v is not null)
            ?? (p["schema"] is { } schema ? SchemaSample.For(doc, schema) : p["default"] ?? (p["enum"] as JsonArray)?.FirstOrDefault());
        if (p["schema"] is not null && node is JsonValue sv && Str(sv) == "string" && p["example"] is null) return "";
        return node switch { null => "", JsonValue v when v.TryGetValue<string>(out var s) => s, _ => node.ToJsonString() };
    }

    static RequestBody BodyFrom(OpenApiDocument doc, JsonObject content)
    {
        var (type, media) = content.Select(c => (c.Key, c.Value as JsonObject)).OrderBy(c => Rank(c.Key)).FirstOrDefault();
        if (media is null) return new RequestBody();
        var sample = MediaSample(doc, media);
        if (type.Contains("json", StringComparison.OrdinalIgnoreCase))
            return new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = Json(sample) };
        if (type is "application/x-www-form-urlencoded" or "multipart/form-data")
        {
            var props = (Deref(doc, media["schema"]) as JsonObject)?["properties"] as JsonObject ?? [];
            var fields = sample as JsonObject;
            if (type == "application/x-www-form-urlencoded")
                return new RequestBody { Mode = BodyMode.UrlEncoded, UrlEncoded = props.Select(p => new KeyValueRow(p.Key, Scalar(fields?[p.Key]))).ToList() };
            return new RequestBody
            {
                Mode = BodyMode.FormData,
                FormData = props.Select(p => Str((p.Value as JsonObject)?["format"]) is "binary" or "base64"
                    ? new FormRow(p.Key, "", FormRowKind.File) : new FormRow(p.Key, Scalar(fields?[p.Key]), FormRowKind.Text)).ToList(),
            };
        }
        var language = type.Contains("xml", StringComparison.OrdinalIgnoreCase) ? RawLanguage.Xml : RawLanguage.Text;
        return new RequestBody { Mode = BodyMode.Raw, Language = language, Raw = sample is JsonValue v && v.TryGetValue<string>(out var text) ? text : "" };
    }

    static int Rank(string type) => type switch
    {
        _ when type.Contains("json", StringComparison.OrdinalIgnoreCase) => 0,
        "application/x-www-form-urlencoded" => 1,
        "multipart/form-data" => 2,
        _ => 3,
    };

    static string Scalar(JsonNode? n) => n switch { null => "", JsonValue v when v.TryGetValue<string>(out var s) => s, _ => n.ToJsonString() };

    static JsonNode? MediaSample(OpenApiDocument doc, JsonObject media) =>
        media["example"]?.DeepClone()
        ?? (media["examples"] as JsonObject)?.Select(e => (Deref(doc, e.Value) as JsonObject)?["value"]).FirstOrDefault(v => v is not null)?.DeepClone()
        ?? SchemaSample.For(doc, media["schema"]);

    static string Json(JsonNode? n) => n?.ToJsonString(Pretty) ?? "";

    static IEnumerable<ExampleSpec> Examples(OpenApiDocument doc, JsonObject op)
    {
        foreach (var (code, responseNode) in op["responses"] as JsonObject ?? [])
        {
            if (!int.TryParse(code, out var status)) continue;
            var (responseTarget, rdoc) = DerefIn(doc, responseNode);
            if (responseTarget is not JsonObject response) continue;
            var description = Str(response["description"]) ?? "";
            if (doc.IsSwagger2)
            {
                if (response["schema"] is null && response["examples"] is null) continue;
                var body = (response["examples"] as JsonObject)?.FirstOrDefault().Value?.DeepClone() ?? SchemaSample.For(rdoc, response["schema"]);
                yield return Example($"{code} {description}".Trim(), status, "application/json", Json(body));
                continue;
            }
            if (response["content"] is not JsonObject content) continue;
            var (type, media) = content.Select(c => (c.Key, c.Value as JsonObject)).OrderBy(c => Rank(c.Key)).FirstOrDefault();
            if (media is null) continue;
            if (media["examples"] is JsonObject named && named.Count > 0)
            {
                foreach (var (exampleName, ex) in named)
                    if ((Deref(rdoc, ex) as JsonObject)?["value"] is { } value)
                        yield return Example(exampleName, status, type, type.Contains("json") ? Json(value) : Scalar(value));
                continue;
            }
            var sample = MediaSample(rdoc, media);
            yield return Example($"{code} {description}".Trim(), status, type, type.Contains("json") ? Json(sample) : Scalar(sample));
        }
    }

    static ExampleSpec Example(string name, int status, string type, string body) => new()
    {
        Name = name.Length > 0 ? name : status.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Status = status,
        Headers = [new KeyValueRow("Content-Type", type)],
        Body = body,
        Language = type.Contains("json") ? "json" : type.Contains("xml") ? "xml" : "text",
    };

    /// <summary>The first requirement whose scheme maps to an auth type.</summary>
    static AuthSpec? AuthFor(OpenApiDocument doc, JsonArray? security)
    {
        if (security is null || security.Count == 0) return null;
        var schemes = (doc.IsSwagger2 ? doc.Root["securityDefinitions"] : doc.Root["components"]?["securitySchemes"]) as JsonObject;
        foreach (var requirement in security.OfType<JsonObject>())
            foreach (var (name, scopes) in requirement)
            {
                if (Deref(doc, schemes?[name]) is not JsonObject scheme) continue;
                var auth = Map(scheme, scopes as JsonArray);
                if (auth is not null) return auth;
            }
        return null;
    }

    static AuthSpec? Map(JsonObject s, JsonArray? scopes)
    {
        var a = new AuthSpec();
        switch (Str(s["type"]))
        {
            case "http" when Str(s["scheme"])?.Equals("bearer", StringComparison.OrdinalIgnoreCase) == true:
                a.Type = "bearer"; a.Fields["token"] = ""; return a;
            case "http" when Str(s["scheme"])?.Equals("basic", StringComparison.OrdinalIgnoreCase) == true:
            case "basic":
                a.Type = "basic"; a.Fields["username"] = ""; a.Fields["password"] = ""; return a;
            case "apiKey":
                a.Type = "apikey"; a.Fields["key"] = Str(s["name"]) ?? ""; a.Fields["value"] = ""; a.Fields["in"] = Str(s["in"]) == "query" ? "query" : "header"; return a;
            case "oauth2":
            {
                a.Type = "oauth2";
                var scope = string.Join(" ", scopes?.Select(Str).Where(x => x is not null) ?? []);
                if (s["flows"] is JsonObject flows)
                {
                    var (flow, f) = flows.Select(x => (x.Key, x.Value as JsonObject)).FirstOrDefault(x => x.Item2 is not null);
                    a.Fields["grant"] = flow switch { "clientCredentials" => "client_credentials", "password" => "password", "implicit" => "implicit", _ => "authorization_code" };
                    a.Fields["auth_url"] = Str(f?["authorizationUrl"]) ?? "";
                    a.Fields["access_token_url"] = Str(f?["tokenUrl"]) ?? "";
                }
                else
                {
                    a.Fields["grant"] = Str(s["flow"]) switch { "application" => "client_credentials", "password" => "password", "implicit" => "implicit", _ => "authorization_code" };
                    a.Fields["auth_url"] = Str(s["authorizationUrl"]) ?? "";
                    a.Fields["access_token_url"] = Str(s["tokenUrl"]) ?? "";
                }
                a.Fields["scope"] = scope;
                return a;
            }
            default: return null;
        }
    }
}
