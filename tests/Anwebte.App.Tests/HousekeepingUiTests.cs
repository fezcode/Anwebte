using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.Tests;

public class HousekeepingUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    WorkspaceSession Open() { var root = _dir.File("ws"); WorkspaceStore.Create(root, "W"); return WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a()); }
    static HistoryEntry Entry(DateTimeOffset at, string path) => new(at, "GET", "http://a" + path, 200, 1, 1, null, new RequestSpec { Url = "http://a" + path }, null);

    [Fact]
    public void History_DeleteEntries_Days_And_All()
    {
        using var s = Open();
        var now = DateTimeOffset.Now;
        s.History.Add(Entry(now, "/1"));
        s.History.Add(Entry(now, "/2"));
        s.History.Add(Entry(now.AddDays(-1), "/old"));
        s.History.Add(Entry(now.AddDays(-2), "/older"));
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager());
        Assert.Equal(3, vm.SidebarVm.History.Count);

        // One entry, from the day's page: the page and the sidebar count follow.
        vm.SidebarVm.ActivateHistory(vm.SidebarVm.History[0]);
        var page = Assert.IsType<HistoryDayPageViewModel>(vm.Editor);
        page.DeleteEntry(page.Entries.Single(e => e.Url == "http://a/1"));
        Assert.Equal(["http://a/2"], page.Entries.Select(e => e.Url));
        Assert.Equal(1, vm.SidebarVm.History[0].Count);

        // The whole day from its page: the page closes.
        page.DeleteDay();
        Assert.IsNotType<HistoryDayPageViewModel>(vm.Editor);
        Assert.Equal(2, vm.SidebarVm.History.Count);

        // A day from the sidebar, then everything.
        vm.SidebarVm.DeleteHistoryDay(vm.SidebarVm.History[0]);
        Assert.Single(vm.SidebarVm.History);
        vm.SidebarVm.ClearHistory();
        Assert.Empty(vm.SidebarVm.History);
        Assert.Empty(s.History.Days());
    }

    [Fact]
    public async Task Runner_DeleteAndClearRuns()
    {
        using var s = Open();
        var c = s.Store.CreateCollection("C");
        var runs = new RunStore(Path.Combine(s.StateDir, "runs"));
        runs.Save(new RunResult { Name = "C", Started = DateTimeOffset.Now });
        runs.Save(new RunResult { Name = "C", Started = DateTimeOffset.Now });
        var page = new RunnerPageViewModel(s, c);
        await page.RecentLoaded;
        Assert.Equal(2, page.RecentRuns.Count);
        await page.DeleteRunAsync(page.RecentRuns[0]);
        Assert.Single(page.RecentRuns);
        await page.ClearRunsAsync();
        Assert.Empty(page.RecentRuns);
        Assert.Empty(runs.List());
    }

    // The settings page applies the theme to the app: it runs on the UI thread.
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Settings_Data_RetentionAndClears()
    {
        using var s = Open();
        var now = DateTimeOffset.Now;
        s.History.Add(Entry(now, "/today"));
        s.History.Add(Entry(now.AddDays(-40), "/old"));
        new RunStore(Path.Combine(s.StateDir, "runs")).Save(new RunResult { Name = "R", Started = now });
        s.Cookies.Store(new Uri("https://example.com/"), ["sid=1; Path=/"]);
        var home = new AppPaths(_dir.File("home"));
        var settings = new SettingsViewModel(new Theming.ThemeManager(), home, new FakeProtector()) { Session = s };

        // Keep 30 days: saved with the settings, and older days go at once.
        Assert.Equal("Forever", settings.HistoryKeepChoices[settings.HistoryKeep]);
        settings.HistoryKeep = settings.HistoryKeepChoices.ToList().IndexOf("30 days");
        settings.Save();
        Assert.Equal(30, AppSettings.Load(home).HistoryKeepDays);
        Assert.Single(s.History.Days());

        settings.ClearHistory();
        Assert.Empty(s.History.Days());
        settings.ClearRuns();
        Assert.Empty(new RunStore(Path.Combine(s.StateDir, "runs")).List());
        settings.ClearCookies();
        Assert.Empty(s.Cookies.All());
        Assert.Contains("cleared", settings.DataMessage);
    }
}
