using Anwebte.Core.Docs;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Docs;

public class DocsTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;
    public DocsTests() => _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());
    public void Dispose() => _dir.Dispose();

    (WorkspaceStore Store, CollectionItem C) Sample(string name = "Shop API", string description = "The **shop** API.")
    {
        var store = new WorkspaceStore(WorkspaceStore.Create(_dir.File("ws" + Guid.NewGuid().ToString("N")[..6]), "W"), _vault);
        var c = store.CreateCollection(name);
        c.Description = description;
        c.Variables.Add(new VariableDef("baseUrl", "https://shop.example"));
        c.Variables.Add(new VariableDef("apiKey", "v4r-s3cret", Secret: true));
        c.Auth.Type = "bearer";
        c.Auth.Fields["token"] = "b34rer-s3cret";
        store.SaveFolder(c);
        var orders = store.CreateFolder(c, "Orders");
        var spec = new RequestSpec { Method = "POST", Url = "{{baseUrl}}/orders", Description = "Creates an order.\n\n- one\n- two" };
        spec.Params.Add(new KeyValueRow("dry", "true"));
        spec.Headers.Add(new KeyValueRow("X-Key", "{{apiKey}}"));
        spec.Body = new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = "{ \"item\": 1 }" };
        var r = store.CreateRequest(orders, "Create order", spec);
        store.SaveExample(r, new ExampleSpec { Name = "Created", Status = 201, Body = "{ \"id\": 9 }", Language = "json" });
        return (store, c);
    }

    [Fact]
    public void Docs_Generate()
    {
        var (store, c) = Sample();
        var html = DocsGenerator.Generate(c, store);
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<title>Shop API</title>", html);
        Assert.Contains("<strong>shop</strong>", html);
        Assert.Contains("Create order", html);
        Assert.Contains("POST", html);
        Assert.Contains("{{baseUrl}}/orders", html);
        Assert.Contains("<li>one</li>", html);
        Assert.Contains("dry", html);
        Assert.Contains("&quot;item&quot;", html);
        Assert.Contains("201", html);
        Assert.Contains("Bearer token", html);
        Assert.Contains("href=\"#", html);
        // Self-contained: nothing loaded from the network.
        Assert.DoesNotContain("<script src", html);
        Assert.DoesNotContain("<link", html);
        Assert.DoesNotContain("http://", html.Replace("http://www.w3.org", ""));
    }

    [Fact]
    public void Docs_EscapeEverything()
    {
        var (store, c) = Sample("<script>alert(1)</script>", "<img src=x onerror=alert(1)> [click](javascript:alert(1)) \"quoted\"");
        var r = c.Descendants().OfType<RequestItem>().Single();
        r.Spec.Url = "{{baseUrl}}/x?\"><script>alert(2)</script>";
        r.Spec.Headers.Add(new KeyValueRow("<b>", "\"'><svg onload=alert(3)>"));
        store.Save(r);
        var html = DocsGenerator.Generate(c, store);
        Assert.DoesNotContain("<script>alert", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<svg", html);
        Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("<b>", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
    }

    [Fact]
    public void Docs_NoSecrets()
    {
        var (store, c) = Sample();
        var html = DocsGenerator.Generate(c, store);
        Assert.DoesNotContain("v4r-s3cret", html);
        Assert.DoesNotContain("b34rer-s3cret", html);
        Assert.Contains("apiKey", html);
    }

    [Theory]
    [InlineData("# Title", "<h1>Title</h1>")]
    [InlineData("Some *em* and **strong** and `code`.", "<p>Some <em>em</em> and <strong>strong</strong> and <code>code</code>.</p>")]
    [InlineData("- a\n- b", "<ul><li>a</li><li>b</li></ul>")]
    [InlineData("1. a\n2. b", "<ol><li>a</li><li>b</li></ol>")]
    [InlineData("```\nx < y\n```", "<pre><code>x &lt; y</code></pre>")]
    [InlineData("[site](https://example.com/a?b=1&c=2)", "<p><a href=\"https://example.com/a?b=1&amp;c=2\" rel=\"noreferrer\">site</a></p>")]
    [InlineData("[bad](javascript:alert(1))", "<p>bad</p>")]
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |", "<table><thead><tr><th>a</th><th>b</th></tr></thead><tbody><tr><td>1</td><td>2</td></tr></tbody></table>")]
    [InlineData("<b>raw</b>", "<p>&lt;b&gt;raw&lt;/b&gt;</p>")]
    public void Markdown_Basics(string md, string html) => Assert.Equal(html, Markdown.ToHtml(md).Replace("\n", ""));
}
