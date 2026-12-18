using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using Anwebte.Core.Run;
using Anwebte.Core.Scripting;

namespace Anwebte.Core.Tests.Run;

public class ReportTests : IDisposable
{
    readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    public static RunResult Sample(string name = "Users API")
    {
        var at = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        return new RunResult
        {
            Name = name, Environment = "Dev", Started = at, Finished = at.AddSeconds(2), Iterations = 1,
            Steps =
            [
                new RunStep(0, "users/list", "List users", "GET", "https://api.example.com/users", 200, "OK", 120.5, 512,
                    [new TestResult("Status code is 200", true, null, "Request List users / test"), new TestResult("<script>alert(1)</script> has & items", false, "expected 1 to equal 2", "Request List users / test"),
                     new TestResult("later", false, null, "s", Skipped: true)],
                    [new ConsoleEntry(at, "log", "listing <users>", "Request List users / pre-request")], null, false),
                new RunStep(0, "users/create", "Create user", "POST", "https://api.example.com/users", null, "", 3, 0, [], [], "Connection refused", false),
                new RunStep(0, "users/ping", "Ping", "GET", "https://api.example.com/ping", 204, "No Content", 10, 0, [], [], null, false),
            ],
        };
    }

    [Fact]
    public void Report_JUnit_ValidAgainstSchema()
    {
        var xml = JUnitReport.Write(Sample());
        var schemas = new XmlSchemaSet();
        schemas.Add(null, Path.Combine(AppContext.BaseDirectory, "Run", "fixtures", "JUnit.xsd"));
        var errors = new List<string>();
        XDocument.Parse(xml).Validate(schemas, (_, e) => errors.Add(e.Message));
        Assert.Empty(errors);
        var doc = XDocument.Parse(xml);
        var suites = doc.Root!.Elements("testsuite").ToList();
        Assert.Equal(3, suites.Count);
        Assert.Equal(("3", "1", "0", "1"), ((string)suites[0].Attribute("tests")!, (string)suites[0].Attribute("failures")!, (string)suites[0].Attribute("errors")!, (string)suites[0].Attribute("skipped")!));
        Assert.Equal("1", (string)suites[1].Attribute("errors")!);
        Assert.Equal("Connection refused", (string)suites[1].Element("testcase")!.Element("error")!.Attribute("message")!);
        Assert.Equal("1", (string)suites[2].Attribute("tests")!);
    }

    [Fact]
    public void Report_Json_RoundTrip()
    {
        var json = JsonReport.Write(Sample());
        var back = JsonReport.Read(json);
        Assert.Equal(Sample().Steps.Count, back.Steps.Count);
        Assert.Equal(Sample().Steps[0].Tests, back.Steps[0].Tests);
        Assert.Equal(("Users API", "Dev", 1, 2), (back.Name, back.Environment, back.TestsPassed, back.TestsTotal));
        Assert.Contains("\"testsFailed\": 1", json);
    }

    [Fact]
    public void Report_Html_SelfContained()
    {
        var html = HtmlReport.Write(Sample());
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("url(", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; has &amp; items", html);
        Assert.Contains("listing &lt;users&gt;", html);
        Assert.Contains("Connection refused", html);
        Assert.Contains("1 of 2 tests passed", html);
    }

    [Fact]
    public void RunStore_KeepsLast50()
    {
        var store = new RunStore(_dir.File("runs"));
        for (var i = 0; i < 55; i++)
        {
            var r = Sample("Run " + i);
            store.Save(r with { });
        }
        var list = store.List();
        Assert.Equal(50, list.Count);
        Assert.Equal("Run 54", list[0].Name);
        Assert.Equal("Run 5", list[^1].Name);
        Assert.Equal("Run 54", store.Load(list[0].Id)!.Name);
        Assert.Equal(50, Directory.GetFiles(_dir.File("runs"), "*.json").Length);
    }
}

public class RunStoreSummaryTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void RunStore_ListsFromSummaries()
    {
        var store = new RunStore(_dir.File("runs"));
        var id = store.Save(ReportTests.Sample("Big run"));
        File.WriteAllText(Path.Combine(_dir.File("runs"), id + ".json"), "not even json");
        var only = Assert.Single(store.List());
        Assert.Equal(("Big run", 3, 1, 2), (only.Name, only.Requests, only.TestsPassed, only.TestsTotal));
    }
}
