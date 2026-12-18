using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class PerfUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task Perf_Page_Render()
    {
        new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        await using var server = await LocalServer.StartAsync();
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var c = s.Store.CreateCollection("Shop");
        s.Store.CreateRequest(c, "Echo", new RequestSpec { Url = server.Url + "/echo" });
        s.Store.CreateRequest(c, "Slow", new RequestSpec { Url = server.Url + "/slow" , Settings = new RequestSettings { TimeoutMs = 200 } });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark });
        vm.SidebarVm.Rebuild();
        vm.SidebarVm.ActivatePerformance(c);
        var page = Assert.IsType<PerfPageViewModel>(vm.Editor);
        page.Users = "4";
        page.Duration = "2";
        page.Shape = page.Shapes.Single(x => x.Value == Core.Run.LoadShape.RampUp);
        page.Ramp = "1";
        await page.RunAsync();
        Assert.False(page.IsRunning);
        Assert.NotNull(page.Result);
        Assert.True(page.Result!.Requests > 0);
        Assert.True(page.Throughput.Count >= 2);
        Assert.Contains(page.Rows, r => r.Name == "Echo" && r.Errors == 0);
        Assert.Contains(page.Rows, r => r.Name == "Slow" && r.Errors > 0);
        Assert.Contains("<svg", page.ReportHtml());
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "perf-olive-dark.png"));
        w.Close();
    }
}
