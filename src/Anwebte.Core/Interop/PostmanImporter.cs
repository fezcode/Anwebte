using System.Text.Json;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Paste;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop;

public enum ImportKind { Unknown, PostmanCollection, PostmanEnvironment, PostmanGlobals, PostmanDump }

public sealed class ImportException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class ImportReport
{
    public int Collections { get; set; }
    public int Folders { get; set; }
    public int Requests { get; set; }
    public int Examples { get; set; }
    public int Environments { get; set; }
    public int SecretsMoved { get; set; }
    public List<string> Warnings { get; } = new();

    public string Summary()
    {
        var parts = new List<string>();
        void Add(int n, string one, string many) { if (n > 0) parts.Add(n == 1 ? $"1 {one}" : $"{n} {many}"); }
        Add(Collections, "collection", "collections");
        Add(Folders, "folder", "folders");
        Add(Requests, "request", "requests");
        Add(Examples, "example", "examples");
        Add(Environments, "environment", "environments");
        var text = parts.Count == 0 ? "Nothing to import." : "Imported " + string.Join(", ", parts) + ".";
        if (SecretsMoved > 0) text += $" {SecretsMoved} secret value{(SecretsMoved == 1 ? "" : "s")} moved to this computer's vault.";
        return text;
    }
}

/// <summary>Postman auth keys ↔ ANWEBTE auth fields, per scheme. Shared by import and export.</summary>
public static class PostmanAuthMap
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Fields = new Dictionary<string, IReadOnlyDictionary<string, string>>
    {
        ["basic"] = new Dictionary<string, string> { ["username"] = "username", ["password"] = "password" },
        ["bearer"] = new Dictionary<string, string> { ["token"] = "token" },
        ["apikey"] = new Dictionary<string, string> { ["key"] = "key", ["value"] = "value", ["in"] = "in" },
        ["digest"] = new Dictionary<string, string>
        {
            ["username"] = "username", ["password"] = "password", ["realm"] = "realm", ["nonce"] = "nonce", ["algorithm"] = "algorithm",
            ["qop"] = "qop", ["opaque"] = "opaque", ["disableRetryRequest"] = "disable_retry",
        },
        ["oauth1"] = new Dictionary<string, string>
        {
            ["consumerKey"] = "consumer_key", ["consumerSecret"] = "consumer_secret", ["token"] = "token", ["tokenSecret"] = "token_secret",
            ["signatureMethod"] = "signature_method", ["timestamp"] = "timestamp", ["nonce"] = "nonce", ["version"] = "version", ["realm"] = "realm",
            ["callback"] = "callback", ["verifier"] = "verifier", ["privateKey"] = "private_key",
        },
        ["oauth2"] = new Dictionary<string, string>
        {
            ["grant_type"] = "grant", ["authUrl"] = "auth_url", ["accessTokenUrl"] = "access_token_url", ["clientId"] = "client_id",
            ["clientSecret"] = "client_secret", ["scope"] = "scope", ["audience"] = "audience", ["resource"] = "resource",
            ["redirect_uri"] = "redirect_uri", ["tokenName"] = "token_name", ["headerPrefix"] = "header_prefix", ["addTokenTo"] = "add_to",
            ["accessToken"] = "access_token", ["username"] = "username", ["password"] = "password", ["client_authentication"] = "client_authentication",
        },
        ["hawk"] = new Dictionary<string, string>
        {
            ["authId"] = "id", ["authKey"] = "auth_key", ["algorithm"] = "algorithm", ["user"] = "user", ["nonce"] = "nonce",
            ["extraData"] = "ext", ["app"] = "app", ["delegation"] = "dlg", ["timestamp"] = "timestamp", ["includePayloadHash"] = "include_payload_hash",
        },
        ["awsv4"] = new Dictionary<string, string>
        {
            ["accessKey"] = "access_key", ["secretKey"] = "secret_key", ["sessionToken"] = "session_token", ["region"] = "region", ["service"] = "service",
        },
        ["ntlm"] = new Dictionary<string, string> { ["username"] = "username", ["password"] = "password", ["domain"] = "domain", ["workstation"] = "workstation" },
        ["edgegrid"] = new Dictionary<string, string>
        {
            ["accessToken"] = "access_token", ["clientToken"] = "client_token", ["clientSecret"] = "client_secret", ["nonce"] = "nonce",
            ["timestamp"] = "timestamp", ["headersToSign"] = "headers_to_sign",
        },
        ["jwt"] = new Dictionary<string, string>
        {
            ["algorithm"] = "algorithm", ["secret"] = "secret", ["isSecretBase64Encoded"] = "secret_base64", ["privateKey"] = "private_key",
            ["payload"] = "payload", ["header"] = "headers", ["addTokenTo"] = "add_to", ["headerPrefix"] = "header_prefix", ["queryParamKey"] = "query_param_key",
        },
        ["asap"] = new Dictionary<string, string>
        {
            ["alg"] = "algorithm", ["iss"] = "issuer", ["sub"] = "subject", ["aud"] = "audience", ["kid"] = "kid", ["privateKey"] = "private_key",
            ["claims"] = "claims", ["exp"] = "expiry",
        },
    };

    /// <summary>Postman value spellings that differ from ANWEBTE's.</summary>
    public static string ValueIn(string type, string field, string value) => (type, field, value) switch
    {
        ("oauth2", "add_to", "queryParams") => "query",
        ("jwt", "add_to", "queryParam") => "query",
        ("oauth2", "client_authentication", "header") => "basic",
        _ => value,
    };

    public static string ValueOut(string type, string field, string value) => (type, field, value) switch
    {
        ("oauth2", "add_to", "query") => "queryParams",
        ("jwt", "add_to", "query") => "queryParam",
        ("oauth2", "client_authentication", "basic") => "header",
        _ => value,
    };
}

/// <summary>Imports Postman v2.0/v2.1 collections, environments, globals and full data dumps into a workspace.</summary>
public static class PostmanImporter
{
    static readonly Regex SecretName = new("(secret|password|passwd|token|api[_-]?key|apikey|private|credential)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static ImportKind Detect(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Detect(doc.RootElement);
        }
        catch (JsonException) { return ImportKind.Unknown; }
    }

    static ImportKind Detect(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return ImportKind.Unknown;
        if (root.TryGetProperty("collections", out _) || (root.TryGetProperty("version", out _) && root.TryGetProperty("environments", out _))) return ImportKind.PostmanDump;
        if (root.TryGetProperty("info", out var info) && info.TryGetProperty("schema", out var schema)
            && schema.GetString()?.Contains("getpostman.com", StringComparison.OrdinalIgnoreCase) == true) return ImportKind.PostmanCollection;
        if (root.TryGetProperty("item", out _) && root.TryGetProperty("info", out _)) return ImportKind.PostmanCollection;
        if (root.TryGetProperty("values", out _))
            return Str(root, "_postman_variable_scope") == "globals" ? ImportKind.PostmanGlobals : ImportKind.PostmanEnvironment;
        return ImportKind.Unknown;
    }

    public static ImportReport Import(string json, WorkspaceStore store)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException e) { throw new ImportException("This file is not JSON, so it is not a Postman export.", e); }
        using (doc)
        {
            var report = new ImportReport();
            switch (Detect(doc.RootElement))
            {
                case ImportKind.PostmanCollection: ImportCollection(doc.RootElement, store, report); break;
                case ImportKind.PostmanEnvironment: ImportEnvironment(doc.RootElement, store, report); break;
                case ImportKind.PostmanGlobals: ImportGlobals(Values(doc.RootElement, "values"), store, report); break;
                case ImportKind.PostmanDump:
                    foreach (var c in Array(doc.RootElement, "collections")) ImportCollection(c, store, report);
                    foreach (var e in Array(doc.RootElement, "environments")) ImportEnvironment(e, store, report);
                    if (doc.RootElement.TryGetProperty("globals", out var g) && g.ValueKind == JsonValueKind.Array) ImportGlobals(g.EnumerateArray(), store, report);
                    break;
                default:
                    throw new ImportException("This JSON is not a Postman collection, environment, globals or data dump.");
            }
            return report;
        }
    }

    /// <summary>Import with every unexpected shape reported as an <see cref="ImportException"/> rather than a crash.</summary>
    public static ImportReport ImportSafely(string json, WorkspaceStore store)
    {
        try { return Import(json, store); }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            throw new ImportException($"This Postman file has an unexpected shape ({e.Message}). What was read before that point was kept.", e);
        }
    }

    // ---- collections ----

    static void ImportCollection(JsonElement root, WorkspaceStore store, ImportReport report)
    {
        var info = root.TryGetProperty("info", out var i) ? i : default;
        var name = info.ValueKind == JsonValueKind.Object ? Str(info, "name") ?? "Imported collection" : "Imported collection";
        var coll = store.CreateCollection(name);
        report.Collections++;
        coll.Description = Description(info.ValueKind == JsonValueKind.Object ? info : root);
        ApplyFolderParts(coll, root, report);
        store.SaveFolder(coll);
        foreach (var item in Array(root, "item")) ImportItem(item, coll, store, report);
        store.SaveFolder(coll);
    }

    static void ApplyFolderParts(FolderItem folder, JsonElement el, ImportReport report)
    {
        if (el.TryGetProperty("auth", out var auth) && auth.ValueKind == JsonValueKind.Object) folder.Auth = Auth(auth, report);
        var (pre, test) = Events(el);
        folder.Scripts = new ScriptSet { Pre = pre, Test = test };
        foreach (var v in Values(el, "variable"))
        {
            var key = Str(v, "key") ?? "";
            if (key.Length == 0) continue;
            var value = ScalarText(v, "value");
            var secret = Str(v, "type") == "secret" || SecretName.IsMatch(key);
            if (secret && value.Length > 0) report.SecretsMoved++;
            folder.Variables.Add(new VariableDef(key, value, secret, !Bool(v, "disabled")));
        }
    }

    static void ImportItem(JsonElement item, FolderItem parent, WorkspaceStore store, ImportReport report)
    {
        var name = Str(item, "name") ?? "Untitled";
        if (item.TryGetProperty("item", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            var folder = store.CreateFolder(parent, name);
            report.Folders++;
            folder.Description = Description(item);
            ApplyFolderParts(folder, item, report);
            store.SaveFolder(folder);
            foreach (var child in children.EnumerateArray()) ImportItem(child, folder, store, report);
            store.SaveFolder(folder);
            return;
        }
        var spec = item.TryGetProperty("request", out var req) ? Request(req, report) : new RequestSpec();
        var (pre, test) = Events(item);
        spec.Scripts = new ScriptSet { Pre = pre, Test = test };
        var r = store.CreateRequest(parent, name, spec);
        report.Requests++;
        foreach (var resp in Array(item, "response"))
        {
            var ex = new ExampleSpec
            {
                Name = Str(resp, "name") ?? "Example",
                Status = Prop(resp, "code", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var c) ? c : 200,
                Reason = Str(resp, "status") ?? "",
                // Cookies a server set are session state, not documentation (as with saved examples).
                Headers = Rows(resp, "header").Where(h => !h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)).ToList(),
                Body = Str(resp, "body") ?? "",
                Language = Str(resp, "_postman_previewlanguage") ?? "text",
            };
            if (Prop(resp, "originalRequest", out var orig) && orig.ValueKind == JsonValueKind.Object) ex.Request = Request(orig, new ImportReport());
            store.SaveExample(r, ex);
            report.Examples++;
        }
    }

    static RequestSpec Request(JsonElement req, ImportReport report)
    {
        var spec = new RequestSpec();
        if (req.ValueKind == JsonValueKind.String)
        {
            spec.Url = req.GetString() ?? "";
            spec.Params = CurlParser.QueryRows(spec.Url);
            return spec;
        }
        if (req.ValueKind != JsonValueKind.Object) return spec;
        var method = (Str(req, "method") ?? "GET").Trim().ToUpperInvariant();
        if (!CodeGen.RenderedRequest.IsToken(method))
        {
            report.Warnings.Add($"Method \"{Str(req, "method")}\" is not a valid HTTP method; the request was imported as GET.");
            method = "GET";
        }
        spec.Method = method;
        spec.Description = Description(req);
        spec.Headers = Rows(req, "header");
        if (req.TryGetProperty("url", out var url))
        {
            if (url.ValueKind == JsonValueKind.String)
            {
                spec.Url = url.GetString() ?? "";
                spec.Params = CurlParser.QueryRows(spec.Url);
            }
            else if (url.ValueKind == JsonValueKind.Object)
            {
                spec.Url = Str(url, "raw") ?? BuildRaw(url);
                spec.Params = url.TryGetProperty("query", out _) ? Rows(url, "query") : CurlParser.QueryRows(spec.Url);
                spec.PathVariables = Rows(url, "variable");
            }
        }
        if (req.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object) spec.Body = Body(body, report);
        if (req.TryGetProperty("auth", out var auth) && auth.ValueKind == JsonValueKind.Object) spec.Auth = Auth(auth, report);
        SiftCredentials(spec, report);
        return spec;
    }

    /// <summary>
    /// Literal credentials in headers (Authorization, API-key headers, Cookie) never reach a file: they move into the
    /// request's auth (whose secrets go to the vault) or are left out with a warning. Headers that only reference a
    /// {{variable}} hold no secret and stay.
    /// </summary>
    static void SiftCredentials(RequestSpec spec, ImportReport report)
    {
        var templated = spec.Headers.Where(h => h.Value.Contains("{{", StringComparison.Ordinal)).ToList();
        spec.Headers = spec.Headers.Except(templated).ToList();
        var authBefore = spec.Auth.Type;
        var sifted = CurlParser.Sift(spec);
        if (sifted.MovedCredentials > 0 && spec.Auth.Type != authBefore)
            foreach (var (field, value) in spec.Auth.Fields)
                if (RequestFileCodec.IsVaulted(field, value)) report.SecretsMoved++;
        foreach (var h in sifted.DroppedHeaders)
            report.Warnings.Add($"Left out the {h} header of \"{spec.Url}\" (a credential); add it back through a variable.");
        if (sifted.Cookies.Count > 0)
            report.Warnings.Add($"Left out the Cookie header of \"{spec.Url}\" (session values).");
        // Keep header order: re-insert the templated headers after the sifted ones.
        spec.Headers = [.. spec.Headers, .. templated];
    }

    static string BuildRaw(JsonElement url)
    {
        var protocol = Str(url, "protocol");
        var host = url.TryGetProperty("host", out var h) ? h.ValueKind == JsonValueKind.Array ? string.Join(".", h.EnumerateArray().Select(x => x.GetString())) : h.GetString() : "";
        var path = url.TryGetProperty("path", out var p) ? p.ValueKind == JsonValueKind.Array ? string.Join("/", p.EnumerateArray().Select(x => x.GetString())) : p.GetString() : "";
        var port = Str(url, "port");
        return (protocol is { Length: > 0 } ? protocol + "://" : "") + host + (port is { Length: > 0 } ? ":" + port : "") + (path is { Length: > 0 } ? "/" + path.TrimStart('/') : "");
    }

    static RequestBody Body(JsonElement body, ImportReport report)
    {
        var b = new RequestBody();
        switch (Str(body, "mode"))
        {
            case "raw":
                b.Mode = BodyMode.Raw;
                b.Raw = Str(body, "raw") ?? "";
                var lang = Prop(body, "options", out var o) && Prop(o, "raw", out var r) ? Str(r, "language") : null;
                b.Language = lang switch { "json" => RawLanguage.Json, "xml" => RawLanguage.Xml, "html" => RawLanguage.Html, "javascript" => RawLanguage.JavaScript, _ => RawLanguage.Text };
                break;
            case "urlencoded":
                b.Mode = BodyMode.UrlEncoded;
                b.UrlEncoded = Rows(body, "urlencoded");
                break;
            case "formdata":
                b.Mode = BodyMode.FormData;
                b.FormData = Array(body, "formdata").Select(f =>
                {
                    var isFile = Str(f, "type") == "file";
                    var value = isFile
                        ? Prop(f, "src", out var src) ? src.ValueKind == JsonValueKind.Array ? src.EnumerateArray().Select(Text).FirstOrDefault() ?? "" : Text(src) : ""
                        : ScalarText(f, "value");
                    return new FormRow(Str(f, "key") ?? "", value, isFile ? FormRowKind.File : FormRowKind.Text, !Bool(f, "disabled"), Str(f, "description"));
                }).ToList();
                break;
            case "file":
                b.Mode = BodyMode.Binary;
                b.BinaryFile = body.TryGetProperty("file", out var file) ? Str(file, "src") : null;
                break;
            case "graphql":
                b.Mode = BodyMode.GraphQL;
                if (body.TryGetProperty("graphql", out var g))
                {
                    b.GraphQLQuery = Str(g, "query") ?? "";
                    b.GraphQLVariables = g.TryGetProperty("variables", out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText() : "";
                }
                break;
        }
        return b;
    }

    static AuthSpec Auth(JsonElement auth, ImportReport report)
    {
        var type = Str(auth, "type") ?? "inherit";
        if (type == "noauth") return new AuthSpec { Type = "none" };
        if (type == "inherit") return new AuthSpec();
        var spec = new AuthSpec { Type = type };
        if (!PostmanAuthMap.Fields.TryGetValue(type, out var map))
        {
            report.Warnings.Add($"Auth type \"{type}\" is not supported; requests using it were imported without auth.");
            return new AuthSpec { Type = "none" };
        }
        // v2.1: array of {key, value}; v2.0: object of key → value.
        var pairs = auth.TryGetProperty(type, out var block)
            ? block.ValueKind == JsonValueKind.Array
                ? block.EnumerateArray().Select(e => (Str(e, "key") ?? "", ScalarText(e, "value")))
                : block.ValueKind == JsonValueKind.Object ? block.EnumerateObject().Select(p => (p.Name, Text(p.Value))) : []
            : [];
        foreach (var (key, value) in pairs)
        {
            if (!map.TryGetValue(key, out var field) || value.Length == 0) continue;
            var v = PostmanAuthMap.ValueIn(type, field, value);
            spec.Fields[field] = v;
            if (RequestFileCodec.IsVaulted(field, v)) report.SecretsMoved++;
        }
        return spec;
    }

    static (string Pre, string Test) Events(JsonElement el)
    {
        string pre = "", test = "";
        foreach (var ev in Array(el, "event"))
        {
            if (!Prop(ev, "script", out var script)) continue;
            var code = Prop(script, "exec", out var exec)
                ? exec.ValueKind == JsonValueKind.Array ? string.Join("\n", exec.EnumerateArray().Select(Text)) : Text(exec)
                : "";
            switch (Str(ev, "listen"))
            {
                case "prerequest": pre = code; break;
                case "test": test = code; break;
            }
        }
        return (pre, test);
    }

    // ---- environments / globals ----

    static void ImportEnvironment(JsonElement root, WorkspaceStore store, ImportReport report)
    {
        var env = store.CreateEnvironment(Str(root, "name") ?? "Imported environment");
        env.Variables = Variables(Values(root, "values"), report);
        store.SaveEnvironment(env);
        report.Environments++;
    }

    static void ImportGlobals(IEnumerable<JsonElement> values, WorkspaceStore store, ImportReport report)
    {
        foreach (var v in Variables(values, report))
        {
            store.Workspace.Globals.RemoveAll(g => g.Key == v.Key);
            store.Workspace.Globals.Add(v);
        }
        store.SaveGlobals();
    }

    static List<VariableDef> Variables(IEnumerable<JsonElement> values, ImportReport report) =>
        values.Select(v =>
        {
            var key = Str(v, "key") ?? "";
            var value = ScalarText(v, "value");
            var secret = Str(v, "type") == "secret" || SecretName.IsMatch(key);
            if (secret && value.Length > 0) report.SecretsMoved++;
            var enabled = !v.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
            return new VariableDef(key, value, secret, enabled);
        }).Where(v => v.Key.Length > 0).ToList();

    // ---- JSON helpers ----

    /// <summary>The object elements of an array property; anything else in it (numbers, strings) is skipped.</summary>
    static IEnumerable<JsonElement> Array(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];

    static IEnumerable<JsonElement> Values(JsonElement el, string name) => Array(el, name);

    static string? Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static string Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => v.GetRawText(),
    };

    static string ScalarText(JsonElement el, string name) => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) ? Text(v) : "";

    static bool Bool(JsonElement el, string name) => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    static bool Prop(JsonElement el, string name, out JsonElement value)
    {
        value = default;
        return el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out value);
    }

    static string Description(JsonElement el) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty("description", out var d)
            ? d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : d.ValueKind == JsonValueKind.Object ? Str(d, "content") ?? "" : ""
            : "";

    static List<KeyValueRow> Rows(JsonElement el, string name) =>
        Array(el, name).Select(r => new KeyValueRow(Str(r, "key") ?? "", ScalarText(r, "value"), !Bool(r, "disabled"), Description(r) is { Length: > 0 } d ? d : null))
            .Where(r => r.Key.Length > 0).ToList();
}
