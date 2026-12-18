using Anwebte.Core.Model;
using Anwebte.Core.Paste;

namespace Anwebte.Core.Tests.Paste;

public class PasteRouterTests
{
    [Fact]
    public void Paste_Curl_StillRoutesToCurl()
    {
        var r = PasteRouter.Parse("curl -X DELETE https://api.example.com/items/7")!;
        Assert.Equal(PasteKind.Curl, r.Kind);
        Assert.Equal("DELETE", r.Spec.Method);
    }

    [Fact]
    public void Paste_Har_Entry()
    {
        var har = """
            {"log":{"version":"1.2","entries":[
              {"startedDateTime":"2026-12-18T10:00:00Z","request":{
                "method":"POST","url":"https://api.example.com/v1/orders?expand=items","httpVersion":"HTTP/2",
                "headers":[{"name":":authority","value":"api.example.com"},{"name":"content-type","value":"application/json"},
                           {"name":"authorization","value":"Bearer abc.def"},{"name":"x-trace","value":"t1"},{"name":"content-length","value":"14"},
                           {"name":"cookie","value":"sid=1; theme=dark"}],
                "queryString":[{"name":"expand","value":"items"}],
                "cookies":[{"name":"sid","value":"1"},{"name":"theme","value":"dark"}],
                "postData":{"mimeType":"application/json","text":"{\"qty\":2}"}},
               "response":{"status":201}},
              {"request":{"method":"GET","url":"https://api.example.com/other","headers":[]}}
            ]}}
            """;
        var r = PasteRouter.Parse(har)!;
        Assert.Equal(PasteKind.Har, r.Kind);
        Assert.Equal(2, r.HarEntries);
        Assert.Equal("POST", r.Spec.Method);
        Assert.Equal("https://api.example.com/v1/orders?expand=items", r.Spec.Url);
        Assert.Equal(["expand"], r.Spec.Params.Select(p => p.Key));
        Assert.Equal(["content-type", "x-trace"], r.Spec.Headers.Select(h => h.Key));
        Assert.Equal("bearer", r.Spec.Auth.Type);
        Assert.Equal(1, r.MovedCredentials);
        Assert.Equal(["sid=1", "theme=dark"], r.Cookies);
        Assert.Equal(BodyMode.Raw, r.Spec.Body.Mode);
        Assert.Equal(RawLanguage.Json, r.Spec.Body.Language);
        Assert.Equal("{\"qty\":2}", r.Spec.Body.Raw);

        // A bare entry, and a bare request object, work too.
        Assert.Equal("GET", PasteRouter.Parse("""{"request":{"method":"GET","url":"https://x.example/a","headers":[]}}""")!.Spec.Method);
        Assert.Equal("https://x.example/b", PasteRouter.Parse("""{"method":"PUT","url":"https://x.example/b","headers":[],"postData":{"mimeType":"application/x-www-form-urlencoded","params":[{"name":"a","value":"1"}]}}""")!.Spec.Url);
    }

    [Fact]
    public void Paste_Har_FormParams()
    {
        var r = PasteRouter.Parse("""{"method":"POST","url":"https://x.example/f","headers":[],"postData":{"mimeType":"application/x-www-form-urlencoded","text":"a=1&b=two%20words"}}""")!;
        Assert.Equal(BodyMode.UrlEncoded, r.Spec.Body.Mode);
        Assert.Equal([("a", "1"), ("b", "two words")], r.Spec.Body.UrlEncoded.Select(p => (p.Key, p.Value)));
    }

    [Fact]
    public void Paste_RawHttp_Request()
    {
        var raw = "POST /v1/login?next=%2Fhome HTTP/1.1\r\nHost: auth.example.com\r\nContent-Type: application/x-www-form-urlencoded\r\nContent-Length: 27\r\nX-Requested-With: XMLHttpRequest\r\nCookie: a=1\r\n\r\nuser=ada&pass=s3cret%21";
        var r = PasteRouter.Parse(raw)!;
        Assert.Equal(PasteKind.RawHttp, r.Kind);
        Assert.Equal("POST", r.Spec.Method);
        Assert.Equal("https://auth.example.com/v1/login?next=%2Fhome", r.Spec.Url);
        Assert.Equal(["Content-Type", "X-Requested-With"], r.Spec.Headers.Select(h => h.Key));
        Assert.Equal(["a=1"], r.Cookies);
        Assert.Equal(BodyMode.UrlEncoded, r.Spec.Body.Mode);
        Assert.Equal([("user", "ada"), ("pass", "s3cret!")], r.Spec.Body.UrlEncoded.Select(p => (p.Key, p.Value)));

        // Absolute target, port 80 host → http, JSON body, LF line endings.
        var r2 = PasteRouter.Parse("PUT http://svc.local:8080/items/1 HTTP/1.1\nContent-Type: application/json\n\n{\"a\":1}\n")!;
        Assert.Equal("http://svc.local:8080/items/1", r2.Spec.Url);
        Assert.Equal(RawLanguage.Json, r2.Spec.Body.Language);
        Assert.Equal("{\"a\":1}", r2.Spec.Body.Raw);
        Assert.Equal("http://legacy.example/x", PasteRouter.Parse("GET /x HTTP/1.0\nHost: legacy.example:80\n")!.Spec.Url);
    }

    [Theory]
    [InlineData("https://api.example.com/users")]
    [InlineData("hello world")]
    [InlineData("{\"name\":\"not a request\"}")]
    [InlineData("GET /only-a-path HTTP/1.1")]
    [InlineData("{ broken json")]
    [InlineData("")]
    public void Paste_Unknown_Untouched(string text) => Assert.Null(PasteRouter.Parse(text));
}
