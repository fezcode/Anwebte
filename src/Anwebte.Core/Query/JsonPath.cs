using System.Text.Json.Nodes;

namespace Anwebte.Core.Query;

/// <summary>
/// The JSONPath subset people use in API tools: <c>$</c>, <c>.name</c>, <c>['name']</c>, <c>[n]</c>, <c>[-n]</c>,
/// <c>[*]</c>, <c>.*</c>, <c>..name</c>, <c>..*</c>.
/// </summary>
public static class JsonPath
{
    public sealed class JsonPathException(string message) : Exception(message);

    /// <summary>True when the path can return more than one value (wildcards or recursive descent).</summary>
    public static bool IsMulti(string path) => path.Contains('*') || path.Contains("..", StringComparison.Ordinal);

    public static IReadOnlyList<JsonNode?> Select(JsonNode? root, string path)
    {
        var p = path.Trim();
        if (!p.StartsWith('$')) p = "$." + p.TrimStart('.');
        var current = new List<JsonNode?> { root };
        var i = 1;
        while (i < p.Length)
        {
            if (p[i] == '.' && i + 1 < p.Length && p[i + 1] == '.')
            {
                i += 2;
                var name = ReadName(p, ref i);
                current = current.SelectMany(Descendants).SelectMany(n => Child(n, name)).ToList();
            }
            else if (p[i] == '.')
            {
                i++;
                var name = ReadName(p, ref i);
                current = current.SelectMany(n => Child(n, name)).ToList();
            }
            else if (p[i] == '[')
            {
                var end = p.IndexOf(']', i);
                if (end < 0) throw new JsonPathException("Missing ]");
                var inner = p[(i + 1)..end].Trim();
                i = end + 1;
                if (inner == "*") current = current.SelectMany(n => Child(n, "*")).ToList();
                else if (inner.Length >= 2 && (inner[0] == '\'' || inner[0] == '"')) current = current.SelectMany(n => Child(n, inner[1..^1])).ToList();
                else if (int.TryParse(inner, out var index))
                    current = current.Select(n => n is JsonArray a && (index < 0 ? a.Count + index : index) is var k && k >= 0 && k < a.Count ? a[k] : Missing)
                        .Where(n => !ReferenceEquals(n, Missing)).ToList();
                else throw new JsonPathException($"Unsupported selector [{inner}]");
            }
            else throw new JsonPathException($"Unexpected '{p[i]}' at {i}");
        }
        return current;
    }

    static readonly JsonNode Missing = JsonValue.Create("\u0000missing")!;

    static string ReadName(string p, ref int i)
    {
        var start = i;
        while (i < p.Length && p[i] != '.' && p[i] != '[') i++;
        if (i == start) throw new JsonPathException("Expected a name");
        return p[start..i];
    }

    static IEnumerable<JsonNode?> Child(JsonNode? node, string name)
    {
        switch (node)
        {
            case JsonObject o when name == "*":
                foreach (var kv in o) yield return kv.Value;
                break;
            case JsonObject o when o.TryGetPropertyValue(name, out var v):
                yield return v;
                break;
            case JsonArray a when name == "*":
                foreach (var v in a) yield return v;
                break;
        }
    }

    static IEnumerable<JsonNode?> Descendants(JsonNode? node)
    {
        yield return node;
        IEnumerable<JsonNode?> children = node switch
        {
            JsonObject o => o.Select(kv => kv.Value),
            JsonArray a => a,
            _ => [],
        };
        foreach (var c in children)
            foreach (var d in Descendants(c)) yield return d;
    }
}
