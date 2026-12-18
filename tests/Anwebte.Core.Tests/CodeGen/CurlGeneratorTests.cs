using Anwebte.Core.CodeGen;
using Anwebte.Core.Model;
using Anwebte.Core.Paste;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Tests.CodeGen;

public class CurlGeneratorTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    RenderedRequest Render(RequestSpec spec, VariableScopes? scopes = null, AuthSpec? auth = null) =>
        RenderedRequest.From(spec, auth ?? spec.Auth, "x", scopes ?? new VariableScopes(), SecretVault.Load(_dir.File("v.bin"), new FakeProtector()), _dir.Path);

    [Theory]
    [InlineData(BodyMode.None)]
    [InlineData(BodyMode.Raw)]
    [InlineData(BodyMode.UrlEncoded)]
    [InlineData(BodyMode.FormData)]
    public void Curl_RoundTripsThroughCurlParser(BodyMode mode)
    {
        var spec = new RequestSpec { Method = mode == BodyMode.None ? "GET" : "POST", Url = "https://api.test/users?q=a b&x='1'" };
        spec.Params = CurlParser.QueryRows(spec.Url);
        spec.Headers.Add(new KeyValueRow("X-Quote", "it's \"quoted\""));
        spec.Body.Mode = mode;
        spec.Body.Language = RawLanguage.Json;
        spec.Body.Raw = "{\"a\":\"it's\"}";
        spec.Body.UrlEncoded.Add(new KeyValueRow("a", "1 2"));
        spec.Body.FormData.Add(new FormRow("name", "ada"));
        spec.Body.FormData.Add(new FormRow("file", "data/a.txt", FormRowKind.File));
        var rendered = Render(spec);
        foreach (var shell in new[] { CurlShell.Bash, CurlShell.Cmd })
        {
            var text = CurlGenerator.Generate(rendered, shell);
            var back = CurlParser.Parse(text)!;
            Assert.Equal(spec.Method, back.Method);
            Assert.Equal(rendered.Url, back.Url);
            Assert.Contains(back.Headers, h => h.Key == "X-Quote" && h.Value == "it's \"quoted\"");
            switch (mode)
            {
                case BodyMode.Raw: Assert.Equal("{\"a\":\"it's\"}", back.Body.Raw); break;
                case BodyMode.UrlEncoded: Assert.Equal([new KeyValueRow("a", "1 2")], back.Body.UrlEncoded); break;
                case BodyMode.FormData:
                    Assert.Contains(new FormRow("name", "ada"), back.Body.FormData);
                    Assert.Contains(back.Body.FormData, f => f.Key == "file" && f.Kind == FormRowKind.File && f.Value.EndsWith("a.txt"));
                    break;
            }
        }
    }

    [Fact]
    public void Render_ResolvesVariablesAndAppliesAuth_ButSkipsDefaultHeaders()
    {
        var scopes = new VariableScopes();
        scopes.Environment["base"] = "https://api.test";
        var spec = new RequestSpec { Url = "{{base}}/me" };
        var auth = new AuthSpec { Type = "bearer" };
        auth.Fields["token"] = "t0k";
        var r = Render(spec, scopes, auth);
        Assert.Equal("https://api.test/me", r.Url);
        Assert.Contains(r.Headers, h => h.Key == "Authorization" && h.Value == "Bearer t0k");
        Assert.DoesNotContain(r.Headers, h => h.Key is "User-Agent" or "Accept-Encoding");
    }

    [Fact]
    public void Render_KeepVariables_LeavesTemplates()
    {
        var r = Render(new RequestSpec { Url = "{{base}}/me" });
        Assert.Equal("{{base}}/me", r.Url);
    }
}
