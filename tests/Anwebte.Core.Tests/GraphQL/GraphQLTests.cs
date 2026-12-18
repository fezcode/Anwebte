using System.Text.Json;
using System.Text.Json.Nodes;
using Anwebte.Core.GraphQL;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.GraphQL;

public class GraphQLTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static JsonObject T(string kind, string name, JsonArray? fields = null, JsonArray? enumValues = null) => new()
    {
        ["kind"] = kind, ["name"] = name, ["description"] = null, ["fields"] = fields, ["enumValues"] = enumValues, ["inputFields"] = null,
    };
    static JsonObject Ref(string kind, string? name, JsonObject? of = null) => new() { ["kind"] = kind, ["name"] = name, ["ofType"] = of };
    static JsonObject F(string name, JsonObject type, JsonArray? args = null, string? description = null) => new()
    {
        ["name"] = name, ["description"] = description, ["args"] = args ?? new JsonArray(), ["type"] = type, ["isDeprecated"] = false,
    };
    static JsonObject A(string name, JsonObject type) => new() { ["name"] = name, ["description"] = null, ["type"] = type, ["defaultValue"] = null };

    public static string SchemaJson()
    {
        var user = Ref("OBJECT", "User");
        var types = new JsonArray(
            T("OBJECT", "Query", new JsonArray(
                F("user", user, new JsonArray(A("id", Ref("NON_NULL", null, Ref("SCALAR", "ID")))), "One user"),
                F("users", Ref("NON_NULL", null, Ref("LIST", null, Ref("NON_NULL", null, Ref("OBJECT", "User"))))))),
            T("OBJECT", "Mutation", new JsonArray(F("createUser", Ref("OBJECT", "User"), new JsonArray(A("name", Ref("NON_NULL", null, Ref("SCALAR", "String"))), A("role", Ref("ENUM", "Role")))))),
            T("OBJECT", "User", new JsonArray(F("id", Ref("SCALAR", "ID")), F("name", Ref("SCALAR", "String")), F("posts", Ref("LIST", null, Ref("OBJECT", "Post"))))),
            T("OBJECT", "Post", new JsonArray(F("title", Ref("SCALAR", "String")), F("author", Ref("OBJECT", "User")))),
            T("ENUM", "Role", enumValues: new JsonArray(new JsonObject { ["name"] = "ADMIN" }, new JsonObject { ["name"] = "USER" })),
            T("SCALAR", "String"), T("SCALAR", "ID"));
        return new JsonObject
        {
            ["data"] = new JsonObject
            {
                ["__schema"] = new JsonObject
                {
                    ["queryType"] = new JsonObject { ["name"] = "Query" }, ["mutationType"] = new JsonObject { ["name"] = "Mutation" },
                    ["subscriptionType"] = null, ["types"] = types,
                },
            },
        }.ToJsonString();
    }

    [Fact]
    public void GraphQL_Introspection_Parse()
    {
        var schema = Introspection.Parse(SchemaJson());
        Assert.Equal(("Query", "Mutation", null), (schema.QueryType, schema.MutationType, schema.SubscriptionType));
        var user = schema.Types["Query"].Fields.Single(f => f.Name == "user");
        Assert.Equal("User", user.Type.Named);
        Assert.Equal("User", user.TypeText);
        Assert.Equal("[User!]!", schema.Types["Query"].Fields.Single(f => f.Name == "users").TypeText);
        Assert.Equal(("id", "ID!"), (user.Args[0].Name, user.Args[0].TypeText));
        Assert.Equal(["ADMIN", "USER"], schema.Types["Role"].EnumValues);
    }

    public static IEnumerable<object[]> Completions() =>
    [
        ["{ us|", new[] { "user", "users" }],
        ["query Q { user(id: 1) { na|", new[] { "name" }],
        ["{ users { posts { author { |", new[] { "id", "name", "posts" }],
        ["{ user(|", new[] { "id" }],
        ["mutation { createUser(name: \"a\", |", new[] { "role" }],
        ["mutation { createUser(role: |", new[] { "ADMIN", "USER" }],
        ["{ users { ... on |", new[] { "Mutation", "Post", "Query", "User" }],
        ["{ user(id: \"{ not a brace\") { |", new[] { "id", "name", "posts" }],
        ["# { comment\n{ |", new[] { "user", "users" }],
    ];

    [Theory]
    [MemberData(nameof(Completions))]
    public void GraphQL_Completion_FieldsArgsTypes(string textWithCursor, string[] expected)
    {
        var schema = Introspection.Parse(SchemaJson());
        var cursor = textWithCursor.IndexOf('|');
        var text = textWithCursor.Remove(cursor, 1);
        var items = Completion.At(schema, text, cursor);
        Assert.Equal(expected.OrderBy(x => x), items.Select(i => i.Label).OrderBy(x => x));
    }

    [Fact]
    public void GraphQL_Send_JsonBody()
    {
        var spec = new RequestSpec { Method = "POST", Url = "https://x.example/graphql" };
        spec.Body.Mode = BodyMode.GraphQL;
        spec.Body.GraphQLQuery = "query A { users { id } } query B { user(id: $id) { name } }";
        spec.Body.GraphQLVariables = "{\"id\": \"{{uid}}\"}";
        spec.Body.GraphQLOperation = "B";
        var scopes = new VariableScopes();
        scopes.Environment["uid"] = "7";
        var p = RequestPreparer.Prepare(new RequestContext(spec, new AuthSpec { Type = "none" }, "", scopes,
            Anwebte.Core.State.SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path));
        var body = JsonNode.Parse(p.Message.Content!.ReadAsStringAsync().Result)!;
        Assert.Equal("B", (string?)body["operationName"]);
        Assert.Equal("7", (string?)body["variables"]!["id"]);
        var back = RequestFileCodec.Read(RequestFileCodec.Write(spec, "r").Text, _ => null);
        Assert.Equal("B", back.Body.GraphQLOperation);
    }

    [Fact]
    public async Task GraphQL_IntrospectionDisabled()
    {
        Task<ResponseResult> Disabled(RequestSpec s, CancellationToken ct) => Task.FromResult(new ResponseResult
        {
            Status = 400, Reason = "Bad Request", Headers = [new("Content-Type", "application/json")],
            Body = ResponseBody.FromText("""{"errors":[{"message":"GraphQL introspection is not allowed"}]}""", "application/json"),
        });
        var r = await Introspection.FetchAsync(Disabled, new RequestSpec { Url = "https://x.example/graphql" }, CancellationToken.None);
        Assert.Null(r.Schema);
        Assert.Contains("introspection is not allowed", r.Error);

        var ok = await Introspection.FetchAsync((s, _) =>
        {
            Assert.Equal("POST", s.Method);
            Assert.Contains("__schema", s.Body.GraphQLQuery);
            return Task.FromResult(new ResponseResult { Status = 200, Body = ResponseBody.FromText(SchemaJson(), "application/json") });
        }, new RequestSpec { Url = "https://x.example/graphql" }, CancellationToken.None);
        Assert.NotNull(ok.Schema);
    }

    [Fact]
    public void GraphQL_SchemaCachedPerUrl()
    {
        var cache = new SchemaCache(_dir.File("state"));
        Assert.Null(cache.Load("https://x.example/graphql"));
        cache.Save("https://x.example/graphql", SchemaJson());
        Assert.NotNull(cache.Load("https://x.example/graphql"));
        Assert.Null(cache.Load("https://other.example/graphql"));
        Assert.All(Directory.GetFiles(_dir.File("state"), "*", SearchOption.AllDirectories), f => Assert.StartsWith(_dir.File("state"), f));
    }
}
