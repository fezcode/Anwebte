using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class ReviewFix09Tests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();
    WorkspaceSession Open(string name) { var root = _dir.File(name); WorkspaceStore.Create(root, "W"); return WorkspaceSession.Open(root, new AppPaths(_dir.File("home-" + name)), new FakeProtector(), a => a()); }
    static int FreePort() { using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); return ((System.Net.IPEndPoint)l.LocalEndpoint).Port; }

    [Fact]
    public async Task Fix_C3_PerfRun_SurvivesNavigation_AndStopsWithTheWorkspace()
    {
        await using var server = await LocalServer.StartAsync();
        var s = Open("perf");
        var c = s.Store.CreateCollection("Load");
        s.Store.CreateRequest(c, "Echo", new RequestSpec { Url = server.Url + "/echo" });
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        vm.SidebarVm.ActivatePerformance(c);
        var page = Assert.IsType<PerfPageViewModel>(vm.Editor);
        page.Users = "2";
        page.Duration = "60";
        var run = page.RunAsync();
        await Task.Delay(300);
        vm.OpenMocks();
        vm.SidebarVm.ActivatePerformance(c);
        var again = Assert.IsType<PerfPageViewModel>(vm.Editor);
        Assert.Same(page, again);
        Assert.True(again.IsRunning);
        s.Dispose();
        Assert.True(await Task.WhenAny(run, Task.Delay(5000)) == run, "the run outlived the workspace");
    }

    sealed class Throwing : IScriptEngine
    {
        public Task<ScriptOutcome> RunAsync(ScriptRun run, ScriptContext context, CancellationToken ct) => throw new InvalidOperationException("engine broke");
    }

    [Fact]
    public async Task Fix_I3_I4_Scheduler_Failures_AndDisposal()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = Open("sched");
        var c = s.Store.CreateCollection("C");
        var r = s.Store.CreateRequest(c, "R", new RequestSpec { Url = server.Url + "/echo" });
        r.Spec.Scripts.Test = "x";
        s.Store.Save(r);
        s.Scripts = new Throwing();
        s.State.Schedules.Add(new ScheduleDef("Broken", c.Slug, EveryMinutes: 60));
        var notes = new List<string>();
        var scheduler = new SchedulerService(s);
        scheduler.Notice += notes.Add;
        var now = DateTimeOffset.Now;
        await scheduler.TickAsync(now);
        Assert.False(s.State.ScheduleRuns["Broken"].Passed);
        Assert.Contains("engine broke", s.State.ScheduleRuns["Broken"].Summary);
        Assert.Contains(notes, n => n.Contains("Broken"));
        // Recorded: not due again until its interval has passed.
        await scheduler.TickAsync(now.AddMinutes(1));
        Assert.Single(notes);

        // Disposed mid-run: the run stops and writes nothing afterwards.
        s.Scripts = new Anwebte.Scripting.JintScriptEngine();
        var slow = s.Store.CreateCollection("Slow");
        s.Store.CreateRequest(slow, "Slow", new RequestSpec { Url = server.Url + "/slow" });
        s.State.Schedules.Add(new ScheduleDef("Slow", slow.Slug, EveryMinutes: 60));
        var other = new SchedulerService(s);
        var tick = other.TickAsync(now);
        await Task.Delay(200);
        other.Dispose();
        Assert.True(await Task.WhenAny(tick, Task.Delay(5000)) == tick, "the run outlived the scheduler");
        Assert.False(s.State.ScheduleRuns.ContainsKey("Slow"));
    }

    [Fact]
    public async Task Fix_I5_I6_MockRows_DoubleStart_AndDetach()
    {
        using var s = Open("mocks");
        var c = s.Store.CreateCollection("C");
        var port = FreePort();
        s.State.Mocks.Add(new MockDef("m", c.Slug, port));
        var page = new MocksPageViewModel(s);
        var row = page.Mocks.Single();
        await Task.WhenAll(row.StartAsync(), row.StartAsync());
        Assert.True(row.IsRunning, row.Status);
        using var http = new HttpClient();
        await http.GetAsync(row.Url + "/a");
        await Task.Delay(100);
        Assert.Single(row.Calls);
        // A page that is left lets go of the server's log.
        page.Dispose();
        await http.GetAsync(row.Url + "/b");
        await Task.Delay(100);
        Assert.Single(row.Calls);
        var fresh = new MocksPageViewModel(s);
        Assert.True(fresh.Mocks.Single().IsRunning);
        await fresh.Mocks.Single().StopAsync();
    }
}
