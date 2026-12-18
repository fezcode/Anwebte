using Anwebte.App.Services;
using Anwebte.App.ViewModels;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Mock.Capture;

namespace Anwebte.App.Tests;

public class ReviewFix010Tests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Fix_C1_I2_VisualizerPage_IsSealedOff()
    {
        var page = VisualizerPage.Build("<p>hi</p><script>new WebSocket('wss://x.example')</script>");
        // Served from a virtual address with a policy that refuses every connection, frame and worker.
        Assert.StartsWith("https://", VisualizerPage.Address);
        foreach (var rule in new[] { "default-src 'none'", "connect-src 'none'", "frame-src 'none'", "worker-src 'none'", "form-action 'none'", "img-src data:" })
            Assert.Contains(rule, page.ContentSecurityPolicy);
        Assert.Contains("<p>hi</p>", page.Html);
        Assert.Contains("RTCPeerConnection", VisualizerPage.DisableScript);
        Assert.Contains("WebSocket", VisualizerPage.DisableScript);

        var vm = new ResponseViewModel(new Core.Http.ResponseResult { Status = 200, Body = Core.Http.ResponseBody.FromText("{}", "application/json") });
        vm.Visualization = "<script>new WebSocket('wss://x.example')</script>";
        Assert.Contains("network", vm.VisualizationNote);
        vm.Visualization = new string('x', ResponseViewModel.MaxVisualizationChars + 1);
        Assert.False(vm.CanVisualize);
        Assert.Contains("too large", vm.VisualizationNote);
    }

    WorkspaceSession Open() { var root = _dir.File("ws"); WorkspaceStore.Create(root, "W"); return WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a()); }

    static CapturedExchange X(string url, string body = "{}") =>
        new(DateTimeOffset.Now, "GET", url, [], "", 200, [new("Content-Type", "application/json")], body, 3, false, null);

    [Fact]
    public void Fix_I4_I5_History_Redacted_And_Filter_Limits()
    {
        using var s = Open();
        var c = s.Store.CreateCollection("C");
        s.Capture = new CaptureProxy(new CaptureOptions(1));
        s.Capture.Log.Add(X("https://api.myhost.example/a?access_token=h1st-t0k&page=1", """{"token":"b0dy-t0k","n":1}"""));
        s.Capture.Log.Add(X("https://tracker.example/pixel"));
        var page = new CapturePageViewModel(s);
        Assert.Equal(2, page.Exchanges.Count);
        page.Filter = "myhost";
        Assert.Single(page.Exchanges);
        page.SaveTarget = c;
        page.SaveSelected();
        Assert.Single(s.Store.Workspace.Collections.Single().Descendants().OfType<Core.Model.RequestItem>());
        page.AddSelectedToHistory();
        var history = string.Concat(Directory.GetFiles(s.StateDir, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.DoesNotContain("h1st-t0k", history);
        Assert.DoesNotContain("b0dy-t0k", history);
        Assert.Contains("page=1", history);
        Assert.DoesNotContain("tracker.example", history);
        s.Capture = null;
    }
}
