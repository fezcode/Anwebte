using System.Text.Json.Nodes;

namespace Anwebte.Core.Interop.OpenApi;

/// <summary>
/// A sample value for a schema: its example, default or first enum value, else one built from its type, properties
/// and items. allOf merges, oneOf/anyOf take the first; a schema already being sampled (a cycle) gives {} or [].
/// </summary>
public static class SchemaSample
{
    const int MaxDepth = 12;

    public static JsonNode? For(OpenApiDocument doc, JsonNode? schema) => Sample(doc, schema, new HashSet<string>(), 0);

    static JsonNode? Sample(OpenApiDocument doc, JsonNode? schema, HashSet<string> visiting, int depth)
    {
        if (schema is not JsonObject s || depth > MaxDepth) return null;
        if (s["$ref"] is JsonValue r && r.TryGetValue<string>(out var reference))
        {
            var key = reference;
            if (!visiting.Add(key)) return new JsonObject();
            try
            {
                var (target, owner) = doc.Resolve(reference);
                return target is null ? new JsonObject() : Sample(owner, target, visiting, depth + 1);
            }
            finally { visiting.Remove(key); }
        }
        if (s["example"] is { } example) return example.DeepClone();
        if (s["examples"] is JsonArray { Count: > 0 } examples) return examples[0]?.DeepClone();
        if (s["const"] is { } constant) return constant.DeepClone();
        if (s["default"] is { } def) return def.DeepClone();
        if (s["enum"] is JsonArray { Count: > 0 } values) return values[0]?.DeepClone();
        if (s["allOf"] is JsonArray all)
        {
            var merged = new JsonObject();
            foreach (var part in all)
                if (Sample(doc, part, visiting, depth + 1) is JsonObject o)
                    foreach (var (k, v) in o) merged[k] = v?.DeepClone();
            return merged;
        }
        if ((s["oneOf"] ?? s["anyOf"]) is JsonArray { Count: > 0 } choices) return Sample(doc, choices[0], visiting, depth + 1);

        var type = s["type"] switch
        {
            JsonValue v when v.TryGetValue<string>(out var t) => t,
            JsonArray a => a.Select(x => x?.GetValue<string>()).FirstOrDefault(x => x is not null and not "null"),
            _ => s["properties"] is not null ? "object" : s["items"] is not null ? "array" : null,
        };
        switch (type)
        {
            case "object":
            {
                var o = new JsonObject();
                if (s["properties"] is JsonObject props)
                    foreach (var (name, prop) in props) o[name] = Sample(doc, prop, visiting, depth + 1);
                return o;
            }
            case "array":
                return s["items"] is { } items && Sample(doc, items, visiting, depth + 1) is var item && item is not null ? new JsonArray(item) : new JsonArray();
            case "integer": return JsonValue.Create(0);
            case "number": return JsonValue.Create(0);
            case "boolean": return JsonValue.Create(true);
            case "string":
                return JsonValue.Create((s["format"] as JsonValue)?.GetValue<string>() switch
                {
                    "date-time" => "2026-01-01T00:00:00Z",
                    "date" => "2026-01-01",
                    "time" => "12:00:00",
                    "uuid" => "00000000-0000-4000-8000-000000000000",
                    "email" => "user@example.com",
                    "uri" or "url" => "https://example.com",
                    "hostname" => "example.com",
                    "ipv4" => "127.0.0.1",
                    "byte" => "",
                    "binary" => "",
                    _ => "string",
                });
            default: return null;
        }
    }
}
