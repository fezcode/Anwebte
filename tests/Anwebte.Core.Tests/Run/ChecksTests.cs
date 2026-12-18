using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.Run;

public class ChecksTests
{
    static ResponseResult Json(string body = """{"id":42,"name":"Ada","token":"t-1","tags":["a","b"],"profile":{"active":true},"none":null}""", int status = 200) => new()
    {
        Status = status, Reason = "OK", Method = "GET", ResolvedUrl = "https://x.example/u",
        Headers = [new("Content-Type", "application/json"), new("X-Rate", "41")],
        Body = ResponseBody.FromText(body, "application/json"),
        Timings = new Timings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(100), TimeSpan.Zero, TimeSpan.FromMilliseconds(120)),
    };

    [Fact]
    public void Codec_AssertionsCaptures_RoundTrip()
    {
        var spec = new RequestSpec { Name = "R", Url = "https://x.example" };
        spec.Assertions.Add(new Assertion(AssertionSource.Status, "", AssertionOp.Equals, "200"));
        spec.Assertions.Add(new Assertion(AssertionSource.JsonPath, "$.name", AssertionOp.Matches, "^A.* #x", Enabled: false));
        spec.Assertions.Add(new Assertion(AssertionSource.Schema, "", AssertionOp.Equals, "{\n  \"type\": \"object\"\n}"));
        spec.Captures.Add(new Capture(CaptureSource.JsonPath, "$.token", "token", VariableScope.Environment));
        spec.Captures.Add(new Capture(CaptureSource.Regex, "id\":(\\d+)", "id", VariableScope.Collection, Enabled: false));
        var back = RequestFileCodec.Read(RequestFileCodec.Write(spec, "r").Text, _ => null);
        Assert.Equal(spec.Assertions, back.Assertions);
        Assert.Equal(spec.Captures, back.Captures);
        var clone = spec.Clone();
        clone.Assertions.Clear();
        Assert.Equal(3, spec.Assertions.Count);
    }

    [Theory]
    [InlineData(AssertionSource.Status, "", AssertionOp.Equals, "200", true)]
    [InlineData(AssertionSource.Status, "", AssertionOp.LessThan, "300", true)]
    [InlineData(AssertionSource.Status, "", AssertionOp.NotEquals, "200", false)]
    [InlineData(AssertionSource.Header, "content-type", AssertionOp.Contains, "json", true)]
    [InlineData(AssertionSource.Header, "X-Rate", AssertionOp.GreaterThan, "40", true)]
    [InlineData(AssertionSource.Header, "X-Missing", AssertionOp.NotExists, "", true)]
    [InlineData(AssertionSource.Header, "X-Missing", AssertionOp.Exists, "", false)]
    [InlineData(AssertionSource.JsonPath, "$.name", AssertionOp.Equals, "Ada", true)]
    [InlineData(AssertionSource.JsonPath, "$.id", AssertionOp.Equals, "42.0", true)]
    [InlineData(AssertionSource.JsonPath, "$.tags", AssertionOp.Contains, "b", true)]
    [InlineData(AssertionSource.JsonPath, "$.tags", AssertionOp.IsType, "array", true)]
    [InlineData(AssertionSource.JsonPath, "$.profile.active", AssertionOp.IsType, "boolean", true)]
    [InlineData(AssertionSource.JsonPath, "$.none", AssertionOp.IsType, "null", true)]
    [InlineData(AssertionSource.JsonPath, "$.missing", AssertionOp.NotExists, "", true)]
    [InlineData(AssertionSource.JsonPath, "$.name", AssertionOp.Matches, "^A[a-z]+$", true)]
    [InlineData(AssertionSource.JsonPath, "$.name", AssertionOp.Matches, "(", false)]
    [InlineData(AssertionSource.Time, "", AssertionOp.LessThan, "500", true)]
    [InlineData(AssertionSource.Size, "", AssertionOp.GreaterThan, "10", true)]
    [InlineData(AssertionSource.Body, "", AssertionOp.NotContains, "secret", true)]
    public void Assertions_Evaluate(AssertionSource source, string property, AssertionOp op, string expected, bool passes)
    {
        var r = AssertionEvaluator.Evaluate(new Assertion(source, property, op, expected), Json());
        Assert.Equal(passes, r.Passed);
        Assert.Equal("assertion", r.Source);
        if (!passes) Assert.False(string.IsNullOrEmpty(r.Error));
    }

    [Fact]
    public void Assertions_XPath()
    {
        var xml = new ResponseResult { Status = 200, Body = ResponseBody.FromText("<a><b id=\"1\">x</b><b id=\"2\">y</b></a>", "application/xml") };
        Assert.True(AssertionEvaluator.Evaluate(new Assertion(AssertionSource.XPath, "//b[@id='2']", AssertionOp.Equals, "y"), xml).Passed);
        Assert.True(AssertionEvaluator.Evaluate(new Assertion(AssertionSource.XPath, "count(//b)", AssertionOp.Equals, "2"), xml).Passed);
        Assert.False(AssertionEvaluator.Evaluate(new Assertion(AssertionSource.XPath, "//c", AssertionOp.Exists, ""), xml).Passed);
    }

    [Fact]
    public void Assertions_NameDescribesCheck()
    {
        var r = AssertionEvaluator.Evaluate(new Assertion(AssertionSource.JsonPath, "$.name", AssertionOp.Equals, "Bob"), Json());
        Assert.Equal("$.name equals Bob", r.Name);
        Assert.Equal("expected Bob but got Ada", r.Error);
    }

    [Fact]
    public void Captures_SetVariable()
    {
        var scopes = new VariableScopes();
        scopes.Environment["keep"] = "old";
        var (changes, console) = CaptureRunner.Run([
            new Capture(CaptureSource.JsonPath, "$.token", "token", VariableScope.Environment),
            new Capture(CaptureSource.Header, "x-rate", "rate", VariableScope.Collection),
            new Capture(CaptureSource.Regex, "\"id\":(\\d+)", "id", VariableScope.Global),
            new Capture(CaptureSource.Status, "", "code", VariableScope.Local),
            new Capture(CaptureSource.JsonPath, "$.profile", "profile", VariableScope.Environment),
            new Capture(CaptureSource.JsonPath, "$.missing", "keep", VariableScope.Environment),
            new Capture(CaptureSource.JsonPath, "$.name", "skipped", VariableScope.Environment, Enabled: false),
        ], Json(), scopes);
        Assert.Equal("t-1", scopes.Environment["token"]);
        Assert.Equal("41", scopes.Collection["rate"]);
        Assert.Equal("42", scopes.Global["id"]);
        Assert.Equal("200", scopes.Local["code"]);
        Assert.Equal("{\"active\":true}", scopes.Environment["profile"]);
        Assert.Equal("old", scopes.Environment["keep"]);
        Assert.False(scopes.Environment.ContainsKey("skipped"));
        Assert.Equal(5, changes.Count);
        Assert.All(changes, c => Assert.Equal("Captures", c.Script));
        Assert.Contains(console, c => c.Level == "warn" && c.Text.Contains("$.missing"));
    }
}
