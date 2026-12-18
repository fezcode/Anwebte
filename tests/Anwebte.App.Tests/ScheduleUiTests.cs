using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class ScheduleUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    WorkspaceSession Open(string name = "ws") { var root = _dir.File(name); WorkspaceStore.Create(root, "W"); return WorkspaceSession.Open(root, new AppPaths(_dir.File("home-" + name)), new FakeProtector(), a => a()); }

    [Fact]
    public async Task Schedule_Runs_And_Saves()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = Open();
        var c = s.Store.CreateCollection("Health");
        var r = s.Store.CreateRequest(c, "Ping", new RequestSpec { Url = server.Url + "/echo" });
        r.Spec.Scripts.Test = "pm.test('up', () => pm.response.to.have.status(200));";
        s.Store.Save(r);
        s.State.Schedules.Add(new ScheduleDef("Every 5", c.Slug, EveryMinutes: 5));
        var notes = new List<string>();
        var scheduler = new SchedulerService(s);
        scheduler.Notice += notes.Add;
        var now = DateTimeOffset.Now;
        await scheduler.TickAsync(now);
        var last = s.State.ScheduleRuns["Every 5"];
        Assert.True(last.Passed, last.Summary);
        Assert.Contains("1 of 1 tests passed", last.Summary);
        Assert.Single(new Core.Run.RunStore(Path.Combine(s.StateDir, "runs")).List());
        // Not due again until 5 minutes later.
        await scheduler.TickAsync(now.AddMinutes(1));
        Assert.Single(new Core.Run.RunStore(Path.Combine(s.StateDir, "runs")).List());
        await scheduler.TickAsync(now.AddMinutes(6));
        Assert.Equal(2, new Core.Run.RunStore(Path.Combine(s.StateDir, "runs")).List().Count);
        Assert.Empty(notes);

        // A failing scheduled run is reported.
        // Edit the request as the workspace has it now (the file watcher may have reloaded it since it was created).
        var current = (RequestItem)s.Workspace.Find(r.RelativePath)!;
        current.Spec.Scripts.Test = "pm.test('down', () => pm.response.to.have.status(500));";
        s.Store.Save(current);
        await scheduler.TickAsync(now.AddMinutes(12));
        Assert.Contains(notes, n => n.Contains("Every 5") && n.Contains("failed"));
    }

    [Fact]
    public async Task Schedule_NoOverlap()
    {
        await using var server = await LocalServer.StartAsync();
        using var s = Open();
        var c = s.Store.CreateCollection("Slow");
        s.Store.CreateRequest(c, "Slow", new RequestSpec { Url = server.Url + "/slow" });
        s.State.Schedules.Add(new ScheduleDef("Fast", c.Slug, EveryMinutes: 1));
        var scheduler = new SchedulerService(s);
        var now = DateTimeOffset.Now;
        var first = scheduler.TickAsync(now);
        var second = scheduler.TickAsync(now.AddMinutes(2));
        Assert.True(scheduler.IsRunning("Fast"));
        await Task.WhenAll(first, second);
        Assert.Single(new Core.Run.RunStore(Path.Combine(s.StateDir, "runs")).List());
    }

    [Fact]
    public async Task Schedule_MissingCollection()
    {
        using var s = Open();
        var c = s.Store.CreateCollection("Gone");
        s.State.Schedules.Add(new ScheduleDef("Orphan", "no-such-collection", EveryMinutes: 5));
        s.State.Schedules.Add(new ScheduleDef("Bad env", c.Slug, Environment: "no-such-env", EveryMinutes: 5));
        var notes = new List<string>();
        var scheduler = new SchedulerService(s);
        scheduler.Notice += notes.Add;
        await scheduler.TickAsync(DateTimeOffset.Now);
        Assert.All(s.State.Schedules, d => Assert.False(d.Enabled));
        Assert.Contains("no longer exists", s.State.ScheduleRuns["Orphan"].Summary);
        Assert.Contains("environment", s.State.ScheduleRuns["Bad env"].Summary);
        Assert.Equal(2, notes.Count);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Schedule_Page_Render()
    {
        new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark }.Apply(Avalonia.Application.Current!);
        var s = Open("render");
        var c = s.Store.CreateCollection("Users API");
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager { Mode = Theming.AppearanceMode.Dark });
        vm.OpenSchedules();
        var page = Assert.IsType<SchedulesPageViewModel>(vm.Editor);
        page.NewName = "Nightly";
        page.NewCollection = page.Collections.Single();
        page.NewDailyAt = "02:00";
        page.Add();
        page.NewName = "Often";
        page.NewEvery = "15";
        page.NewDailyAt = "";
        page.Add();
        Assert.Equal(2, page.Rows.Count);
        Assert.Contains("anwebte-cli run", page.Rows[0].CliCommand);
        Assert.Contains("--collection \"Users API\"", page.Rows[0].CliCommand);
        Assert.Contains("daily at 02:00", page.Rows[0].When);
        Assert.Contains("every 15 minutes", page.Rows[1].When);
        var w = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "schedules-olive-dark.png"));
        w.Close();
    }
}
