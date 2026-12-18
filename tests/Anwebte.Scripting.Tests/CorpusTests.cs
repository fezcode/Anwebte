using System.Text.Json.Nodes;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.Variables;

namespace Anwebte.Scripting.Tests;

/// <summary>Postman scripts as people write them (docs examples and common community forms), run unchanged.</summary>
public class CorpusTests
{
    const string DefaultBody = """{"id":42,"name":"Ada","value":100,"token":"eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJhZGEiLCJyb2xlIjoiYWRtaW4ifQ.sig","created":"2026-12-18T10:00:00Z","items":[{"id":1,"name":"one"},{"id":2,"name":"two"}],"profile":{"role":"admin","active":true}}""";

    static JsonArray Corpus() => (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Corpus", "postman-snippets.json")))!;

    public static IEnumerable<object[]> Names() => Corpus().Select(e => new object[] { (string)e!["name"]! });

    [Fact]
    public void Corpus_HasAtLeast40Snippets() => Assert.True(Corpus().Count >= 40);

    [Theory]
    [MemberData(nameof(Names))]
    public async Task Corpus_PostmanSnippets(string name)
    {
        var e = Corpus().Single(x => (string)x!["name"]! == name)!;
        var r = e["response"];
        var type = (string?)r?["contentType"] ?? "application/json; charset=utf-8";
        var status = (int?)r?["status"] ?? 200;
        var ctx = new ScriptContext
        {
            EventName = (string)e["event"]!,
            RequestName = "Corpus request",
            Request = new RequestSpec { Method = "GET", Url = "https://api.example.com/users/42" },
            Scopes = new VariableScopes(),
            Response = (string)e["event"]! == "test" ? new ResponseResult
            {
                Status = status, Reason = (string?)r?["reason"] ?? "OK", Method = "GET", ResolvedUrl = "https://api.example.com/users/42",
                Headers = [new("Content-Type", type), new("X-Request-Id", "r1")],
                Body = ResponseBody.FromText((string?)r?["body"] ?? DefaultBody, type),
                Timings = new Timings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(85)),
            } : null,
        };
        var o = await new JintScriptEngine().RunAsync(new ScriptRun(name, (string)e["script"]!), ctx, CancellationToken.None);
        Assert.True(o.Ok, o.Error);
        if (e["tests"] is JsonObject tests)
            Assert.Equal(tests.Select(t => (t.Key, (bool)t.Value!)).OrderBy(t => t.Key), ctx.Tests.Select(t => (t.Name, t.Passed)).OrderBy(t => t.Name));
        if (e["console"] is JsonArray console)
            Assert.Equal(console.Select(c => (string)c!), o.Console.Select(c => c.Text));
        if (e["vars"] is JsonObject vars)
            foreach (var (key, value) in vars)
            {
                var dot = key.IndexOf('.');
                var scope = Enum.Parse<VariableScope>(key[..dot], ignoreCase: true);
                Assert.Equal((string)value!, ctx.Scopes.Of(scope)[key[(dot + 1)..]]);
            }
        if (e["request"]?["headers"] is JsonObject headers)
            foreach (var (k, v) in headers)
                Assert.Equal((string)v!, ctx.Request.Headers.Single(h => h.Key == k).Value);
    }
}
