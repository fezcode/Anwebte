using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Anwebte.Core.Http;
using Anwebte.Core.Interop.OpenApi;
using Anwebte.Core.Model;

namespace Anwebte.Core.Run;

/// <summary>What a response is checked against: a failure (an undocumented status, a missing file or operation), or a JSON Schema for ajv.</summary>
public sealed record ContractCase(string Name, string? Failure, string? Schema);

/// <summary>
/// Contract checking: a request generated from a linked OpenAPI file has its response validated against the
/// operation's documented response for that status (the exact code, then 2XX-style ranges, then default).
/// </summary>
public sealed class ContractCheck(string workspaceRoot)
{
    readonly ConcurrentDictionary<string, (long Ticks, OpenApiDocument Doc)> _docs = new(StringComparer.OrdinalIgnoreCase);

    public ContractCase? For(RequestItem item, ResponseResult response)
    {
        var operation = item.Spec.Operation;
        if (operation.Length == 0 || response.Status is not int status) return null;
        WorkspaceItem? p = item;
        while (p is not null and not CollectionItem) p = p.Parent;
        if (p is not CollectionItem { OpenApi.Length: > 0 } collection) return null;
        var name = $"Contract: {status} from {operation}";
        var path = Path.IsPathRooted(collection.OpenApi) ? collection.OpenApi : Path.Combine(workspaceRoot, collection.OpenApi);
        OpenApiDocument doc;
        try { doc = Load(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Interop.ImportException)
        {
            return new ContractCase(name, $"the OpenAPI file {collection.OpenApi} could not be read: {e.Message}", null);
        }
        var space = operation.IndexOf(' ');
        var method = space > 0 ? operation[..space].ToLowerInvariant() : "";
        var opPath = space > 0 ? operation[(space + 1)..] : operation;
        if (doc.Root["paths"]?[opPath]?[method] is not JsonObject op) return new ContractCase(name, $"{operation} is not in the OpenAPI file any more", null);
        var responses = op["responses"] as JsonObject;
        var code = status.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var documented = responses?[code] ?? responses?[code[0] + "XX"] ?? responses?[code[0] + "xx"] ?? responses?["default"];
        if (Deref(doc, documented) is not JsonObject r) return new ContractCase(name, $"{status} is not a documented response of {operation}", null);
        var schema = doc.IsSwagger2 ? r["schema"]
            : (r["content"] as JsonObject)?.Where(c => c.Key.Contains("json", StringComparison.OrdinalIgnoreCase)).Select(c => c.Value?["schema"]).FirstOrDefault(s => s is not null);
        var body = response.Body is { IsBinary: false } b ? b.ReadText(1) : "";
        if (schema is null || body.Length == 0) return new ContractCase(name, null, null);
        return new ContractCase(name, null, Inline(doc, schema, new HashSet<string>(), 0)?.ToJsonString());
    }

    OpenApiDocument Load(string path)
    {
        var ticks = File.GetLastWriteTimeUtc(path).Ticks;
        if (_docs.TryGetValue(path, out var cached) && cached.Ticks == ticks) return cached.Doc;
        if (new FileInfo(path).Length > OpenApiDocument.MaxBytes) throw new Interop.ImportException("it is larger than 5 MB");
        var doc = OpenApiDocument.Load(path);
        _docs[path] = (ticks, doc);
        return doc;
    }

    static JsonNode? Deref(OpenApiDocument doc, JsonNode? node)
    {
        for (var i = 0; i < 16 && node is JsonObject o && o["$ref"] is JsonValue v && v.TryGetValue<string>(out var r); i++) node = doc.Resolve(r).Node;
        return node;
    }

    // OpenAPI-only words, removed so the schema reads the same to a JSON Schema validator.
    static readonly HashSet<string> Dropped = ["nullable", "example", "discriminator", "xml", "externalDocs", "deprecated", "format"];

    /// <summary>The schema with every $ref inlined (a cycle becomes {}, which accepts anything) and nullable as a type union.</summary>
    static JsonNode? Inline(OpenApiDocument doc, JsonNode? node, HashSet<string> visiting, int depth)
    {
        if (depth > 32) return new JsonObject();
        switch (node)
        {
            case JsonObject o when o["$ref"] is JsonValue v && v.TryGetValue<string>(out var reference):
            {
                if (!visiting.Add(reference)) return new JsonObject();
                try
                {
                    var (target, owner) = doc.Resolve(reference);
                    return target is null ? new JsonObject() : Inline(owner, target, visiting, depth + 1);
                }
                finally { visiting.Remove(reference); }
            }
            case JsonObject o:
            {
                var copy = new JsonObject();
                foreach (var (k, v) in o)
                    if (!Dropped.Contains(k)) copy[k] = k is "properties" or "patternProperties" or "definitions" or "$defs"
                        ? InlineMap(doc, v, visiting, depth) : Inline(doc, v, visiting, depth + 1);
                if (o["nullable"] is JsonValue n && n.TryGetValue<bool>(out var nullable) && nullable && copy["type"] is JsonValue t && t.TryGetValue<string>(out var type))
                    copy["type"] = new JsonArray(type, "null");
                return copy;
            }
            case JsonArray a:
                return new JsonArray(a.Select(x => Inline(doc, x, visiting, depth + 1)).ToArray());
            default:
                return node?.DeepClone();
        }
    }

    // Property names are names, not keywords: "example" as a property stays.
    static JsonNode? InlineMap(OpenApiDocument doc, JsonNode? node, HashSet<string> visiting, int depth)
    {
        if (node is not JsonObject o) return node?.DeepClone();
        var copy = new JsonObject();
        foreach (var (k, v) in o) copy[k] = Inline(doc, v, visiting, depth + 1);
        return copy;
    }
}
