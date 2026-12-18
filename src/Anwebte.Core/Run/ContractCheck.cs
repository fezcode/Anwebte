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

    readonly ConcurrentDictionary<string, string?> _schemas = new(StringComparer.Ordinal);

    /// <summary>The contract for a response, or null when the request has none. A document that cannot be read or used is a failed check, never an exception.</summary>
    public ContractCase? For(RequestItem item, ResponseResult response)
    {
        try { return ForCore(item, response); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or KeyNotFoundException or System.Text.Json.JsonException or Interop.ImportException)
        {
            return item.Spec.Operation.Length == 0 ? null : new ContractCase($"Contract: {response.Status} from {item.Spec.Operation}", "the contract could not be checked: " + e.Message, null);
        }
    }

    ContractCase? ForCore(RequestItem item, ResponseResult response)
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
        var (pathItem, pathDoc) = Deref(doc, (doc.Root["paths"] as JsonObject)?[opPath]);
        if ((pathItem as JsonObject)?[method] is not JsonObject op) return new ContractCase(name, $"{operation} is not in the OpenAPI file any more", null);
        var responses = op["responses"] as JsonObject;
        doc = pathDoc;
        var code = status.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var documented = responses?[code] ?? responses?[code[0] + "XX"] ?? responses?[code[0] + "xx"] ?? responses?["default"];
        var (target, owner) = Deref(doc, documented);
        if (target is not JsonObject r) return new ContractCase(name, $"{status} is not a documented response of {operation}", null);
        var schema = owner.IsSwagger2 || r["schema"] is not null && r["content"] is null ? r["schema"]
            : (r["content"] as JsonObject)?.Where(c => c.Key.Contains("json", StringComparison.OrdinalIgnoreCase)).Select(c => (c.Value as JsonObject)?["schema"]).FirstOrDefault(s => s is not null);
        var body = response.Body is { IsBinary: false } b ? b.ReadText(1) : "";
        if (schema is null || body.Length == 0) return new ContractCase(name, null, null);
        // Inlined once per file version, operation and documented response.
        var key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{operation}|{status}";
        var inlined = _schemas.GetOrAdd(key, _ => Inline(owner, schema, new HashSet<string>(), 0, new Budget())?.ToJsonString());
        return new ContractCase(name, null, inlined);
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

    static (JsonNode? Node, OpenApiDocument Doc) Deref(OpenApiDocument doc, JsonNode? node)
    {
        for (var i = 0; i < 16 && node is JsonObject o && o["$ref"] is JsonValue v && v.TryGetValue<string>(out var r); i++) (node, doc) = doc.Resolve(r);
        return (node, doc);
    }

    // Past this many inlined nodes the rest of the schema accepts anything (a schema whose $refs fan out stays bounded).
    sealed class Budget { public int Left = 50_000; }

    // OpenAPI-only words, removed so the schema reads the same to a JSON Schema validator.
    static readonly HashSet<string> Dropped = ["nullable", "example", "discriminator", "xml", "externalDocs", "deprecated", "format"];

    /// <summary>The schema with every $ref inlined (a cycle becomes {}, which accepts anything) and nullable as a type union.</summary>
    static JsonNode? Inline(OpenApiDocument doc, JsonNode? node, HashSet<string> visiting, int depth, Budget budget)
    {
        if (depth > 32 || --budget.Left < 0) return new JsonObject();
        switch (node)
        {
            case JsonObject o when o["$ref"] is JsonValue v && v.TryGetValue<string>(out var reference):
            {
                if (!visiting.Add(reference)) return new JsonObject();
                try
                {
                    var (target, owner) = doc.Resolve(reference);
                    return target is null ? new JsonObject() : Inline(owner, target, visiting, depth + 1, budget);
                }
                finally { visiting.Remove(reference); }
            }
            case JsonObject o:
            {
                var copy = new JsonObject();
                foreach (var (k, v) in o)
                    if (!Dropped.Contains(k)) copy[k] = k is "properties" or "patternProperties" or "definitions" or "$defs"
                        ? InlineMap(doc, v, visiting, depth, budget) : Inline(doc, v, visiting, depth + 1, budget);
                // OpenAPI 3.0's boolean exclusiveMinimum/Maximum: as JSON Schema's numbers.
                foreach (var (excl, bound) in new[] { ("exclusiveMinimum", "minimum"), ("exclusiveMaximum", "maximum") })
                    if (copy[excl] is JsonValue ev && ev.TryGetValue<bool>(out var exclusive))
                    {
                        copy.Remove(excl);
                        if (exclusive && copy[bound] is { } b) { copy.Remove(bound); copy[excl] = b; }
                    }
                if (o["nullable"] is JsonValue n && n.TryGetValue<bool>(out var nullable) && nullable)
                {
                    if (copy["enum"] is JsonArray values && !values.Any(x => x is null)) values.Add(null);
                    if (copy["type"] is JsonValue t && t.TryGetValue<string>(out var type)) copy["type"] = new JsonArray(type, "null");
                    else if (copy["type"] is null) return new JsonObject { ["anyOf"] = new JsonArray(copy, new JsonObject { ["type"] = "null" }) };
                }
                return copy;
            }
            case JsonArray a:
                return new JsonArray(a.Select(x => Inline(doc, x, visiting, depth + 1, budget)).ToArray());
            default:
                return node?.DeepClone();
        }
    }

    // Property names are names, not keywords: "example" as a property stays.
    static JsonNode? InlineMap(OpenApiDocument doc, JsonNode? node, HashSet<string> visiting, int depth, Budget budget)
    {
        if (node is not JsonObject o) return node?.DeepClone();
        var copy = new JsonObject();
        foreach (var (k, v) in o) copy[k] = Inline(doc, v, visiting, depth + 1, budget);
        return copy;
    }
}
