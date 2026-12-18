using System.Diagnostics;
using System.Text;
using Anwebte.App.ViewModels;
using Anwebte.Core.Http;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;

namespace Anwebte.App.Tests;

public class ResponsePaneTests
{
    static ResponseResult Ok(ResponseBody body, int status = 200, string reason = "OK") => new()
    {
        Status = status, Reason = reason, Body = body, HttpVersion = new Version(1, 1),
        Headers = [new("Content-Type", body.ContentType ?? ""), new("Set-Cookie", "sid=abc; Path=/; HttpOnly")],
        Timings = new Timings(TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(7), TimeSpan.FromMilliseconds(12),
            TimeSpan.FromMilliseconds(58), TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(84)),
        ResolvedUrl = "https://api.test/users/1", Method = "GET",
    };

    [Fact]
    public async Task Json_PrettyAndTree()
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromText("{\"id\":1,\"name\":\"Ada\",\"tags\":[\"a\",\"b\"],\"n\":{\"x\":null}}", "application/json")));
        await vm.LoadAsync();
        Assert.True(vm.CanPretty);
        Assert.Equal("json", vm.Language);
        Assert.Equal("{\n  \"id\": 1,\n  \"name\": \"Ada\",\n  \"tags\": [\n    \"a\",\n    \"b\"\n  ],\n  \"n\": {\n    \"x\": null\n  }\n}", vm.PrettyText);
        Assert.Equal(["id", "name", "tags", "n"], vm.Tree.Select(n => n.Key));
        Assert.Equal("1", vm.Tree[0].Preview);
        Assert.Equal("[2]", vm.Tree[2].Preview);
        Assert.Equal(["0", "1"], vm.Tree[2].Children.Select(c => c.Key));
        Assert.Equal("pretty", vm.View);
    }

    [Fact]
    public async Task Json_KeepsUnicodeAndBigNumbers()
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromText("{\"s\":\"çağ 😀\",\"big\":12345678901234567890123}", "application/json")));
        await vm.LoadAsync();
        Assert.Contains("çağ 😀", vm.PrettyText);
        Assert.Contains("12345678901234567890123", vm.PrettyText);
    }

    [Fact]
    public async Task Xml_Pretty()
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromText("<a><b>1</b><b>2</b></a>", "application/xml")));
        await vm.LoadAsync();
        Assert.Equal("xml", vm.Language);
        Assert.Equal("<a>\n  <b>1</b>\n  <b>2</b>\n</a>", vm.PrettyText!.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task InvalidJson_FallsBackToRaw()
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromText("{nope", "application/json")));
        await vm.LoadAsync();
        Assert.False(vm.CanPretty);
        Assert.Equal("raw", vm.View);
        Assert.Equal("{nope", vm.RawText);
    }

    [Fact]
    public async Task Response_Binary_ShowsHexHead()
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromBytes([0, 1, 2, 0xFF, 0x41], "application/octet-stream")));
        await vm.LoadAsync();
        Assert.Equal("hex", vm.View);
        Assert.StartsWith("00000000  00 01 02 FF 41", vm.HexText);
        Assert.EndsWith("|....A|", vm.HexText!.Split('\n')[0].TrimEnd());
    }

    [Theory]
    [InlineData(ErrorKind.Dns, "Could not resolve host api.test")]
    [InlineData(ErrorKind.Refused, "api.test refused the connection")]
    [InlineData(ErrorKind.Timeout, "No response within")]
    [InlineData(ErrorKind.Tls, "TLS handshake failed")]
    public void Error_ShowsKindMessage(ErrorKind kind, string expected)
    {
        var vm = new ResponseViewModel(new ResponseResult
        {
            ErrorKind = kind, ErrorMessage = "No response within 200 ms", ResolvedUrl = "https://api.test/x", Method = "GET",
        });
        Assert.Equal("error", vm.StatusClass);
        Assert.Contains(expected, vm.ErrorText);
    }

    [Fact]
    public async Task Filter_JsonPath()
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromText("{\"users\":[{\"name\":\"Ada\",\"a\":{\"name\":\"deep\"}},{\"name\":\"Bob\"}]}", "application/json")));
        await vm.LoadAsync();
        vm.Filter = "$.users[*].name";
        Assert.Equal("[\n  \"Ada\",\n  \"Bob\"\n]", vm.DisplayText);
        vm.Filter = "$..name";
        Assert.Equal("[\n  \"Ada\",\n  \"deep\",\n  \"Bob\"\n]", vm.DisplayText);
        vm.Filter = "$.users[1]";
        Assert.Equal("{\n  \"name\": \"Bob\"\n}", vm.DisplayText);
        vm.Filter = "$.nope";
        Assert.Equal("No match", vm.FilterStatus);
        vm.Filter = "";
        Assert.Equal(vm.PrettyText, vm.DisplayText);
    }

    [Fact]
    public async Task Filter_XPath()
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromText("<a><b>1</b><b>2</b></a>", "application/xml")));
        await vm.LoadAsync();
        vm.Filter = "//b[2]";
        Assert.Equal("<b>2</b>", vm.DisplayText);
    }

    [AvaloniaFact]
    public async Task LargeBody_DoesNotBlockUi()
    {
        var path = Path.Combine(Path.GetTempPath(), "anwebte-big-" + Guid.NewGuid().ToString("N") + ".body");
        await File.WriteAllTextAsync(path, "[" + string.Join(",", Enumerable.Repeat("{\"k\":\"vvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvv\"}", 800_000)) + "]");
        var vm = new ResponseViewModel(Ok(ResponseBody.FromFile(path, "application/json")));
        var sw = Stopwatch.StartNew();
        var ran = TimeSpan.Zero;
        Dispatcher.UIThread.Post(() => ran = sw.Elapsed);
        var load = vm.LoadAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.True(ran < TimeSpan.FromMilliseconds(100), $"UI job waited {ran.TotalMilliseconds} ms");
        await load;
        Assert.True(vm.IsLarge);
        Assert.Equal("raw", vm.View);
        Assert.True(vm.RawText!.Length <= ResponseViewModel.MaxDisplayChars);
        vm.Dispose();
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(200, "ok")]
    [InlineData(204, "ok")]
    [InlineData(302, "redirect")]
    [InlineData(404, "client_error")]
    [InlineData(503, "server_error")]
    public void StatusClass_ColorsByCode(int code, string cls)
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromText(""), code, "X"));
        Assert.Equal(cls, vm.StatusClass);
        Assert.Equal(cls switch { "ok" => "StatusOk", "redirect" => "StatusRedirect", "client_error" => "StatusClientError", _ => "StatusServerError" }, vm.StatusBrushKey);
    }

    [Fact]
    public void SizeAndTimeAndCookies()
    {
        var vm = new ResponseViewModel(Ok(ResponseBody.FromText(new string('x', 1536))));
        Assert.Equal("1.5 KB", vm.SizeText);
        Assert.Equal("84 ms", vm.TimeText);
        var c = Assert.Single(vm.Cookies);
        Assert.Equal(("sid", "abc", "/", true), (c.Name, c.Value, c.Path, c.HttpOnly));
        Assert.Equal(5, vm.TimelineBars.Count);
        Assert.Equal("Wait", vm.TimelineBars[3].Label);
    }
}

public class WaterfallViewTests
{
    [Fact]
    public void Hops_BecomeTimelineGroups_WithCertificateCard()
    {
        var t = new Timings(TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(10), default, TimeSpan.FromMilliseconds(20));
        var cert = new CertificateInfo("CN=api.example.com", "CN=Example CA", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30),
            ["api.example.com"], "ABCD", ["CN=api.example.com", "CN=Example CA"], "None");
        var result = new ResponseResult
        {
            Status = 200, Reason = "OK", Body = ResponseBody.FromText("ok"), Timings = t, Method = "GET", ResolvedUrl = "https://api.example.com/b",
            Hops =
            [
                new Hop("GET", "http://api.example.com/a", 301, "Moved Permanently", [new("Location", "https://api.example.com/b")], t, null),
                new Hop("GET", "https://api.example.com/b", 200, "OK", [], t, cert),
            ],
        };
        var vm = new ResponseViewModel(result);
        Assert.Equal(2, vm.HopRows.Count);
        Assert.Equal("301 Moved Permanently", vm.HopRows[0].StatusText);
        Assert.Equal("StatusRedirect", vm.HopRows[0].StatusBrushKey);
        Assert.Equal(5, vm.HopRows[0].Bars.Count);
        Assert.Null(vm.HopRows[0].Certificate);
        Assert.Equal("CN=api.example.com", vm.HopRows[1].Certificate!.Subject);
        Assert.Contains("expires in", vm.HopRows[1].CertificateExpiry);
        Assert.True(vm.HasRedirects);
    }
}
