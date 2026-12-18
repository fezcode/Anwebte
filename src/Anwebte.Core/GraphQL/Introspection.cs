using System.Text.Json.Nodes;
using Anwebte.Core.Http;
using Anwebte.Core.Model;

namespace Anwebte.Core.GraphQL;

public sealed record IntrospectionResult(GqlSchema? Schema, string? Json, string? Error);

/// <summary>Fetches and reads a GraphQL schema through the standard introspection query.</summary>
public static class Introspection
{
    public const string Query = """
        query IntrospectionQuery {
          __schema {
            queryType { name } mutationType { name } subscriptionType { name }
            types {
              kind name description
              fields(includeDeprecated: true) { name description args { name description type { ...TypeRef } defaultValue } type { ...TypeRef } isDeprecated }
              inputFields { name description type { ...TypeRef } defaultValue }
              enumValues(includeDeprecated: true) { name }
            }
          }
        }
        fragment TypeRef on __Type { kind name ofType { kind name ofType { kind name ofType { kind name ofType { kind name ofType { kind name ofType { kind name } } } } } } }
        """;

    /// <summary>Sends the introspection query to the request's URL, with its headers and auth. Only when the user asks.</summary>
    public static async Task<IntrospectionResult> FetchAsync(Func<RequestSpec, CancellationToken, Task<ResponseResult>> send, RequestSpec request, CancellationToken ct)
    {
        var spec = request.Clone();
        spec.Method = "POST";
        spec.Body = new RequestBody { Mode = BodyMode.GraphQL, GraphQLQuery = Query };
        spec.Scripts = new ScriptSet();
        var r = await send(spec, ct).ConfigureAwait(false);
        using var body = r.Body;
        if (r.IsError) return new IntrospectionResult(null, null, "The schema could not be fetched: " + r.ErrorMessage);
        var text = body is { IsBinary: false } b ? b.ReadText(50_000_000) : "";
        try
        {
            var schema = Parse(text);
            return new IntrospectionResult(schema, text, null);
        }
        catch (FormatException)
        {
            string? message = null;
            try { message = (string?)JsonNode.Parse(text)?["errors"]?[0]?["message"]; } catch (System.Text.Json.JsonException) { }
            return new IntrospectionResult(null, null,
                $"The server did not return a schema ({r.Status} {r.Reason}{(message is null ? "" : ": " + message)}). It may not allow introspection; the query still works, without completion.");
        }
    }

    /// <summary>Reads an introspection response ({"data":{"__schema":…}} or the bare __schema).</summary>
    public static GqlSchema Parse(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException e) { throw new FormatException("not JSON: " + e.Message); }
        var schema = root?["data"]?["__schema"] ?? root?["__schema"] ?? throw new FormatException("no __schema in the response");
        var types = new Dictionary<string, GqlType>(StringComparer.Ordinal);
        foreach (var t in schema["types"] as JsonArray ?? [])
        {
            if (t is not JsonObject o || (string?)o["name"] is not { } name) continue;
            types[name] = new GqlType((string?)o["kind"] ?? "", name, (string?)o["description"],
                (o["fields"] as JsonArray ?? []).OfType<JsonObject>().Select(Field).ToList(),
                (o["inputFields"] as JsonArray ?? []).OfType<JsonObject>().Select(Arg).ToList(),
                (o["enumValues"] as JsonArray ?? []).OfType<JsonObject>().Select(e => (string?)e["name"] ?? "").Where(n => n.Length > 0).ToList());
        }
        return new GqlSchema((string?)schema["queryType"]?["name"], (string?)schema["mutationType"]?["name"], (string?)schema["subscriptionType"]?["name"], types);
    }

    static GqlField Field(JsonObject f) => new((string?)f["name"] ?? "", Ref(f["type"]), (f["args"] as JsonArray ?? []).OfType<JsonObject>().Select(Arg).ToList(),
        (string?)f["description"], (bool?)f["isDeprecated"] ?? false);

    static GqlArg Arg(JsonObject a) => new((string?)a["name"] ?? "", Ref(a["type"]), (string?)a["description"], (string?)a["defaultValue"]);

    static TypeRef Ref(JsonNode? n) => n is JsonObject o
        ? new TypeRef((string?)o["kind"] ?? "", (string?)o["name"], o["ofType"] is JsonObject inner ? Ref(inner) : null)
        : new TypeRef("SCALAR", "Unknown", null);
}

/// <summary>Fetched schemas per endpoint URL, kept in local state (not in the workspace).</summary>
public sealed class SchemaCache(string stateDir)
{
    string FileFor(string url)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
        return Path.Combine(stateDir, "graphql", hash + ".json");
    }

    public void Save(string url, string json)
    {
        var f = FileFor(url);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, json);
    }

    public GqlSchema? Load(string url)
    {
        var f = FileFor(url);
        if (!File.Exists(f)) return null;
        try { return Introspection.Parse(File.ReadAllText(f)); }
        catch (Exception e) when (e is IOException or FormatException) { return null; }
    }
}
