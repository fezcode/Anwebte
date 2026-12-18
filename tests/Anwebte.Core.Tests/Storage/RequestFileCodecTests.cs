using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Storage;

public class RequestFileCodecTests
{
    static string N(string s) => s.Replace("\r\n", "\n");

    static RequestSpec Full(BodyMode mode)
    {
        var s = new RequestSpec
        {
            Name = "Create user",
            Description = "Makes a user.\nSecond line.",
            Method = "POST",
            Url = "{{base}}/users/:id",
        };
        s.Params.Add(new KeyValueRow("include", "profile", true, "Expand"));
        s.PathVariables.Add(new KeyValueRow("id", "42"));
        s.Headers.Add(new KeyValueRow("Accept", "application/json"));
        s.Headers.Add(new KeyValueRow("X-Debug", "1", Enabled: false));
        s.Auth.Type = "basic";
        s.Auth.Fields["username"] = "ada";
        s.Auth.Fields["password"] = "{{pw}}";
        s.Settings.FollowRedirects = false;
        s.Settings.TimeoutMs = 5000;
        s.Settings.HttpVersion = "2";
        s.Scripts.Pre = "pm.environment.set('a', 1);";
        s.Scripts.Test = "pm.test('ok', () => pm.response.to.have.status(200));";
        s.Body.Mode = mode;
        switch (mode)
        {
            case BodyMode.Raw: s.Body.Language = RawLanguage.Json; s.Body.Raw = "{\n  \"a\": 1\n}"; break;
            case BodyMode.UrlEncoded: s.Body.UrlEncoded.Add(new KeyValueRow("a", "1")); s.Body.UrlEncoded.Add(new KeyValueRow("b", "2")); break;
            case BodyMode.FormData: s.Body.FormData.Add(new FormRow("name", "ada")); s.Body.FormData.Add(new FormRow("avatar", "img/a.png", FormRowKind.File)); break;
            case BodyMode.Binary: s.Body.BinaryFile = "data/blob.bin"; break;
            case BodyMode.GraphQL: s.Body.GraphQLQuery = "query { me { id } }"; s.Body.GraphQLVariables = "{\"x\": 1}"; break;
        }
        return s;
    }

    static RequestSpec RoundTrip(RequestSpec spec, string slug = "req")
    {
        var output = RequestFileCodec.Write(spec, slug);
        return RequestFileCodec.Read(output.Text, name => output.Sidecars.TryGetValue(name, out var v) ? v : null);
    }

    [Theory]
    [InlineData(BodyMode.None)]
    [InlineData(BodyMode.Raw)]
    [InlineData(BodyMode.UrlEncoded)]
    [InlineData(BodyMode.FormData)]
    [InlineData(BodyMode.Binary)]
    [InlineData(BodyMode.GraphQL)]
    public void RoundTrip_FullRequest(BodyMode mode)
    {
        var spec = Full(mode);
        Assert.Equivalent(spec, RoundTrip(spec), strict: true);
    }

    [Fact]
    public void Write_UsesSpecKeyOrderAndOmitsDefaults()
    {
        var spec = new RequestSpec { Name = "Get user", Url = "{{base}}/users" };
        var text = N(RequestFileCodec.Write(spec, "get-user").Text);
        Assert.Equal("(anwebte) 1\n(name) Get user\n(method) GET\n(url) {{base}}/users\n", text);
    }

    [Theory]
    [InlineData("a #b")]
    [InlineData(" lead")]
    [InlineData("trail ")]
    [InlineData("\"quoted\"")]
    [InlineData("x\ty")]
    [InlineData("line1\n\nline3")]
    [InlineData("a\r\nb")]
    [InlineData("#start")]
    [InlineData("(paren) x")]
    [InlineData("  indented\n    more  \n")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("1.0")]
    [InlineData("nil")]
    public void RoundTrip_HostileValues(string value)
    {
        var spec = new RequestSpec { Name = "n", Url = "http://x/" + value.Replace("\n", "").Replace("\r", "") };
        spec.Headers.Add(new KeyValueRow("X-Val", value.Replace("\n", "").Replace("\r", "")));
        spec.Body.Mode = BodyMode.Raw;
        spec.Body.Language = RawLanguage.Text;
        spec.Body.Raw = value;
        spec.Scripts.Test = value;
        var back = RoundTrip(spec, "req");
        Assert.Equal(spec.Url, back.Url);
        Assert.Equal(spec.Headers[0].Value, back.Headers[0].Value);
        Assert.Equal(value, back.Body.Raw);
        Assert.Equal(value, back.Scripts.Test);
    }

    [Fact]
    public void Write_UnrepresentableBody_UsesSidecar()
    {
        var spec = new RequestSpec { Name = "n" };
        spec.Body.Mode = BodyMode.Raw;
        spec.Body.Language = RawLanguage.Text;
        spec.Body.Raw = "a\r\nb";
        spec.Scripts.Test = "x \n";
        var output = RequestFileCodec.Write(spec, "req");
        Assert.Contains("req.body.txt", output.Sidecars.Keys);
        Assert.Contains("req.test.js", output.Sidecars.Keys);
        Assert.Contains("(raw_file) req.body.txt", N(output.Text));
    }

    [Fact]
    public void Write_SensitiveAuthLiteral_NotInText()
    {
        var spec = new RequestSpec { Name = "n" };
        spec.Auth.Type = "bearer";
        spec.Auth.Fields["token"] = "s3cret";
        var output = RequestFileCodec.Write(spec, "req");
        Assert.DoesNotContain("s3cret", output.Text);
        Assert.Contains("(vault)", output.Text);
        Assert.Contains("token", output.Text);
        var back = RequestFileCodec.Read(output.Text, _ => null);
        Assert.Contains("token", back.Auth.VaultFields);
        Assert.False(back.Auth.Fields.ContainsKey("token"));
    }

    [Fact]
    public void Write_SensitiveAuthVariable_StaysInFile()
    {
        var spec = new RequestSpec { Name = "n" };
        spec.Auth.Type = "bearer";
        spec.Auth.Fields["token"] = "{{apiToken}}";
        var output = RequestFileCodec.Write(spec, "req");
        Assert.Contains("{{apiToken}}", output.Text);
        Assert.DoesNotContain("(vault)", output.Text);
    }

    [Fact]
    public void Read_HeadersWithDuplicateKeysAndDisabledRows()
    {
        var text = """
            (anwebte) 1
            (name) n
            (method) GET
            (url) http://x
            (headers)
              > (header)
                (key) X-A
                (value) 1
              > (header)
                (key) X-A
                (value) 2
                (disabled) true
            """;
        var spec = RequestFileCodec.Read(text, _ => null);
        Assert.Equal(2, spec.Headers.Count);
        Assert.Equal(new KeyValueRow("X-A", "1"), spec.Headers[0]);
        Assert.Equal(new KeyValueRow("X-A", "2", Enabled: false), spec.Headers[1]);
    }
}
