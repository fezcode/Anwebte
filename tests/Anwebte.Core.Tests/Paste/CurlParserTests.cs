using Anwebte.Core.Model;
using Anwebte.Core.Paste;

namespace Anwebte.Core.Tests.Paste;

public class CurlParserTests
{
    [Fact]
    public void Parse_ChromeCopyAsCurlBash()
    {
        var text = """
            curl 'https://api.example.com/v1/users?page=2&q=a%20b' \
              -H 'accept: application/json' \
              -H 'authorization: Bearer abc' \
              -H 'content-type: application/json' \
              --data-raw $'{"name":"Ada","bio":"it\'s me\\n"}' \
              --compressed
            """;
        var spec = CurlParser.Parse(text)!;
        Assert.Equal("POST", spec.Method);
        Assert.Equal("https://api.example.com/v1/users?page=2&q=a%20b", spec.Url);
        Assert.Equal([new KeyValueRow("page", "2"), new KeyValueRow("q", "a b")], spec.Params);
        Assert.Equal(2, spec.Headers.Count);
        Assert.Equal("bearer", spec.Auth.Type);
        Assert.Equal("abc", spec.Auth.Fields["token"]);
        Assert.Equal(BodyMode.Raw, spec.Body.Mode);
        Assert.Equal(RawLanguage.Json, spec.Body.Language);
        Assert.Equal("{\"name\":\"Ada\",\"bio\":\"it's me\\n\"}", spec.Body.Raw);
    }

    [Fact]
    public void Parse_ChromeCopyAsCurlCmd()
    {
        var text = "curl ^\"https://api.example.com/v1/items^\" ^\r\n  -H ^\"accept: */*^\" ^\r\n  -H ^\"content-type: application/json^\" ^\r\n  --data-raw ^\"^{^\\^\"a^\\^\":1^}^\" ^\r\n  --compressed";
        var spec = CurlParser.Parse(text)!;
        Assert.Equal("POST", spec.Method);
        Assert.Equal("https://api.example.com/v1/items", spec.Url);
        Assert.Equal(new KeyValueRow("accept", "*/*"), spec.Headers[0]);
        Assert.Equal("{\"a\":1}", spec.Body.Raw);
    }

    [Fact]
    public void Parse_FormFields()
    {
        var spec = CurlParser.Parse("curl -F 'name=Ada' -F 'avatar=@/tmp/a.png;type=image/png' https://x.test/up")!;
        Assert.Equal("POST", spec.Method);
        Assert.Equal(BodyMode.FormData, spec.Body.Mode);
        Assert.Equal([new FormRow("name", "Ada"), new FormRow("avatar", "/tmp/a.png", FormRowKind.File)], spec.Body.FormData);
    }

    [Fact]
    public void Parse_UrlEncodedData()
    {
        var spec = CurlParser.Parse("curl https://x.test/login -d 'user=ada' --data 'pw=a%20b' -XPUT")!;
        Assert.Equal("PUT", spec.Method);
        Assert.Equal(BodyMode.UrlEncoded, spec.Body.Mode);
        Assert.Equal([new KeyValueRow("user", "ada"), new KeyValueRow("pw", "a b")], spec.Body.UrlEncoded);
    }

    [Fact]
    public void Parse_BasicAuthAndFlags()
    {
        var spec = CurlParser.Parse("curl -sSLk -u ada:s3cret --max-time 10 \"https://x.test/me\"")!;
        Assert.Equal("GET", spec.Method);
        Assert.Equal("basic", spec.Auth.Type);
        Assert.Equal("ada", spec.Auth.Fields["username"]);
        Assert.Equal("s3cret", spec.Auth.Fields["password"]);
        Assert.False(spec.Settings.VerifyTls);
        Assert.True(spec.Settings.FollowRedirects);
    }

    [Fact]
    public void Parse_GetWithDataG()
    {
        var spec = CurlParser.Parse("curl -G https://x.test/search -d q=ada -d n=5")!;
        Assert.Equal("GET", spec.Method);
        Assert.Equal("https://x.test/search?q=ada&n=5", spec.Url);
        Assert.Equal(BodyMode.None, spec.Body.Mode);
    }

    [Fact]
    public void Parse_HeadAndCookieAndUserAgent()
    {
        var spec = CurlParser.Parse("curl -I -b 'sid=1' -A 'bot/1' https://x.test/")!;
        Assert.Equal("HEAD", spec.Method);
        Assert.DoesNotContain(spec.Headers, h => h.Key == "Cookie");
        Assert.Equal(["sid=1"], CurlParser.ParseWithReport("curl -I -b 'sid=1' -A 'bot/1' https://x.test/")!.Cookies);
        Assert.Contains(new KeyValueRow("User-Agent", "bot/1"), spec.Headers);
    }

    [Theory]
    [InlineData("https://x.test/", false)]
    [InlineData("curling is fun", false)]
    [InlineData("curl https://x.test", true)]
    [InlineData("  curl.exe -X POST https://x.test", true)]
    public void LooksLikeCurl(string text, bool expected) => Assert.Equal(expected, CurlParser.LooksLikeCurl(text));

    [Fact]
    public void Parse_NoUrl_ReturnsNull() => Assert.Null(CurlParser.Parse("curl -H 'a: b'"));
}
