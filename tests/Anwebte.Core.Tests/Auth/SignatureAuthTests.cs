using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Anwebte.Core.Auth;

namespace Anwebte.Core.Tests.Auth;

public class SignatureAuthTests
{
    static HttpRequestMessage Req(HttpMethod m, string url, string? body = null, string? contentType = null)
    {
        var r = new HttpRequestMessage(m, url);
        if (body is not null)
        {
            r.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            if (contentType is not null) r.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }
        return r;
    }

    static readonly Dictionary<string, string> Aws = new()
    {
        ["access_key"] = "AKIDEXAMPLE", ["secret_key"] = "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY",
        ["region"] = "us-east-1", ["service"] = "service", ["timestamp"] = "20150830T123600Z",
    };

    [Fact]
    public void SigV4_MatchesAwsTestSuite_GetVanilla()
    {
        var r = Req(HttpMethod.Get, "https://example.amazonaws.com/");
        new AwsSigV4Auth().Apply(r, Aws);
        Assert.Equal("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/service/aws4_request, SignedHeaders=host;x-amz-date, " +
            "Signature=5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31", r.Headers.GetValues("Authorization").Single());
        Assert.Equal("20150830T123600Z", r.Headers.GetValues("X-Amz-Date").Single());
    }

    [Fact]
    public void SigV4_MatchesAwsTestSuite_QueryOrderKeyCase()
    {
        var r = Req(HttpMethod.Get, "https://example.amazonaws.com/?Param2=value2&Param1=value1");
        new AwsSigV4Auth().Apply(r, Aws);
        Assert.EndsWith("Signature=b97d918cfa904a5beff61c982a1b6f458b799221646efd99d3219ec94cdf2500", r.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public void SigV4_SessionTokenAndBodyHash()
    {
        var f = new Dictionary<string, string>(Aws) { ["session_token"] = "tok", ["service"] = "s3" };
        var r = Req(HttpMethod.Put, "https://bucket.s3.amazonaws.com/key", "hello", "text/plain");
        new AwsSigV4Auth().Apply(r, f);
        Assert.Equal("tok", r.Headers.GetValues("X-Amz-Security-Token").Single());
        Assert.Equal(Convert.ToHexString(SHA256.HashData("hello"u8.ToArray())).ToLowerInvariant(), r.Headers.GetValues("x-amz-content-sha256").Single());
        Assert.Contains("SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date;x-amz-security-token", r.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public void Hawk_MatchesSpecExample()
    {
        var r = Req(HttpMethod.Get, "http://example.com:8000/resource/1?b=1&a=2");
        new HawkAuth().Apply(r, new Dictionary<string, string>
        {
            ["id"] = "dh37fgj492je", ["auth_key"] = "werxhqb98rpaxn39848xrunpaw3489ruxnpa98w4rxn", ["algorithm"] = "sha256",
            ["timestamp"] = "1353832234", ["nonce"] = "j4h3g2", ["ext"] = "some-app-ext-data",
        });
        Assert.Equal("Hawk id=\"dh37fgj492je\", ts=\"1353832234\", nonce=\"j4h3g2\", ext=\"some-app-ext-data\", mac=\"6R4rV5iE+NPoym+WwjeHzjAGXUtLNIxmo1vpMofpLAE=\"",
            r.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public void EdgeGrid_FollowsEg1Algorithm()
    {
        // Recomputes EG1-HMAC-SHA256 as Akamai documents it: key = b64(HMAC(secret, timestamp)),
        // data = METHOD \t scheme \t host \t path+query \t headers \t content-hash \t auth-prefix.
        var r = Req(HttpMethod.Post, "https://akab.luna.akamaiapis.net/api/v1/x?y=1", "{\"a\":1}", "application/json");
        r.Headers.TryAddWithoutValidation("X-Test", "  one   two ");
        new EdgeGridAuth().Apply(r, new Dictionary<string, string>
        {
            ["client_token"] = "ct", ["access_token"] = "at", ["client_secret"] = "SECRET", ["timestamp"] = "20240101T00:00:00+0000",
            ["nonce"] = "n1", ["headers_to_sign"] = "X-Test",
        });
        var prefix = "EG1-HMAC-SHA256 client_token=ct;access_token=at;timestamp=20240101T00:00:00+0000;nonce=n1;";
        var bodyHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("{\"a\":1}")));
        var data = string.Join("\t", "POST", "https", "akab.luna.akamaiapis.net", "/api/v1/x?y=1", "x-test:one two", bodyHash, prefix);
        var key = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes("SECRET"), Encoding.UTF8.GetBytes("20240101T00:00:00+0000")));
        var sig = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(data)));
        Assert.Equal(prefix + "signature=" + sig, r.Headers.GetValues("Authorization").Single());
    }

    static (JsonElement Header, JsonElement Payload, byte[] Signed, byte[] Sig) Split(string jwt)
    {
        var p = jwt.Split('.');
        static byte[] D(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/') + new string('=', (4 - s.Length % 4) % 4));
        return (JsonDocument.Parse(D(p[0])).RootElement, JsonDocument.Parse(D(p[1])).RootElement, Encoding.ASCII.GetBytes(p[0] + "." + p[1]), D(p[2]));
    }

    [Fact]
    public void Jwt_HS256_And_RS256_Verify()
    {
        var r = Req(HttpMethod.Get, "https://x.test/");
        new JwtAuth().Apply(r, new Dictionary<string, string> { ["algorithm"] = "HS256", ["secret"] = "k3y", ["payload"] = "{\"sub\":\"ada\"}" });
        var jwt = r.Headers.Authorization!.Parameter!;
        var (h, pl, signed, sig) = Split(jwt);
        Assert.Equal("HS256", h.GetProperty("alg").GetString());
        Assert.Equal("ada", pl.GetProperty("sub").GetString());
        Assert.Equal(HMACSHA256.HashData("k3y"u8.ToArray(), signed), sig);

        using var rsa = RSA.Create(2048);
        var r2 = Req(HttpMethod.Get, "https://x.test/");
        new JwtAuth().Apply(r2, new Dictionary<string, string> { ["algorithm"] = "RS256", ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(), ["payload"] = "{}" });
        var (_, _, signed2, sig2) = Split(r2.Headers.Authorization!.Parameter!);
        Assert.True(rsa.VerifyData(signed2, sig2, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    [Fact]
    public void Jwt_ES256_And_Query()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var r = Req(HttpMethod.Get, "https://x.test/a");
        new JwtAuth().Apply(r, new Dictionary<string, string>
        {
            ["algorithm"] = "ES256", ["private_key"] = ec.ExportPkcs8PrivateKeyPem(), ["payload"] = "{}", ["add_to"] = "query", ["query_param_key"] = "jwt",
        });
        var q = r.RequestUri!.Query;
        Assert.StartsWith("?jwt=", q);
        var (_, _, signed, sig) = Split(Uri.UnescapeDataString(q[5..]));
        Assert.True(ec.VerifyData(signed, sig, HashAlgorithmName.SHA256));
    }

    [Fact]
    public void Asap_ClaimsAndKid()
    {
        using var rsa = RSA.Create(2048);
        var r = Req(HttpMethod.Get, "https://x.test/");
        new AsapAuth().Apply(r, new Dictionary<string, string>
        {
            ["issuer"] = "svc-a", ["audience"] = "svc-b", ["kid"] = "svc-a/key1", ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(), ["expiry"] = "60",
        });
        var (h, pl, signed, sig) = Split(r.Headers.Authorization!.Parameter!);
        Assert.Equal("Bearer", r.Headers.Authorization.Scheme);
        Assert.Equal("svc-a/key1", h.GetProperty("kid").GetString());
        Assert.Equal("svc-a", pl.GetProperty("iss").GetString());
        Assert.Equal("svc-b", pl.GetProperty("aud").GetString());
        Assert.Equal(60, pl.GetProperty("exp").GetInt64() - pl.GetProperty("iat").GetInt64());
        Assert.False(string.IsNullOrEmpty(pl.GetProperty("jti").GetString()));
        Assert.True(rsa.VerifyData(signed, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }
}
