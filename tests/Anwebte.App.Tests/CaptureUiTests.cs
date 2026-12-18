using System.Net;
using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class CaptureUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();
    static int FreePort() { using var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task Capture_Page_Render()
    {
        new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var target = s.Store.CreateCollection("Captured");
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark });
        vm.OpenCapture();
        var page = Assert.IsType<CapturePageViewModel>(vm.Editor);
        Assert.False(page.RootInstalled);
        page.Port = FreePort().ToString();
        await page.StartAsync();
        Assert.True(page.IsRunning, page.Status);
        using (var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy(page.ProxyUrl), UseProxy = true }))
        {
            var req = new HttpRequestMessage(HttpMethod.Get, server.Url + "/echo?from=capture");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer c4p-ui-t0k");
            await http.SendAsync(req);
        }
        for (var i = 0; i < 100 && page.Exchanges.Count == 0; i++) await Task.Delay(20);
        var row = Assert.Single(page.Exchanges);
        Assert.Contains("/echo?from=capture", row.Url);
        page.Selected = row;
        page.SaveTarget = page.Collections.Single(c => c.Name == "Captured");
        page.SaveSelected();
        Assert.Contains("1 request", page.Message);
        var saved = s.Store.Workspace.Collections.Single(c => c.Name == "Captured").Descendants().OfType<RequestItem>().Single();
        Assert.Equal("bearer", saved.Spec.Auth.Type);
        page.AddSelectedToHistory();
        Assert.Contains(s.History.Days().SelectMany(d => s.History.Day(d)), h => h.Url.Contains("from=capture"));

        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "capture-olive-dark.png"));
        w.Close();
        await page.StopAsync();
        Assert.False(page.IsRunning);
        s.Dispose();
    }
}
