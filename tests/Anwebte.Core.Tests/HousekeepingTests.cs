using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;

namespace Anwebte.Core.Tests;

public class HousekeepingTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static HistoryEntry Entry(DateTimeOffset at, string path) => new(at, "GET", "http://a" + path, 200, 1, 1, null, new RequestSpec { Url = "http://a" + path }, null);

    [Fact]
    public void History_DeleteEntry_DeleteDay_Clear()
    {
        var store = new HistoryStore(_dir.File("history"));
        var today = DateTimeOffset.Now;
        var yesterday = today.AddDays(-1);
        store.Add(Entry(today, "/1"));
        store.Add(Entry(today, "/2"));
        store.Add(Entry(today, "/3"));
        store.Add(Entry(yesterday, "/old"));
        var day = DateOnly.FromDateTime(today.LocalDateTime);

        Assert.True(store.Delete(day, store.Day(day)[1]));
        Assert.Equal(["http://a/1", "http://a/3"], store.Day(day).Select(e => e.Url));
        Assert.Equal(2, store.CountFor(day));
        // New entries still append after a delete.
        store.Add(Entry(today, "/4"));
        Assert.Equal(3, store.Day(day).Count);

        // Deleting a day's last entry removes the day.
        var old = DateOnly.FromDateTime(yesterday.LocalDateTime);
        Assert.True(store.Delete(old, store.Day(old).Single()));
        Assert.DoesNotContain(old, store.Days());

        store.DeleteDay(day);
        Assert.Empty(store.Days());
        Assert.Equal(0, store.CountFor(day));

        store.Add(Entry(today, "/5"));
        store.Clear();
        Assert.Empty(store.Days());
        Assert.Empty(store.Search("a"));
    }

    [Fact]
    public void History_Prune_KeepsTheLastDays()
    {
        var store = new HistoryStore(_dir.File("history"));
        var now = DateTimeOffset.Now;
        foreach (var back in new[] { 0, 1, 6, 7, 30, 400 }) store.Add(Entry(now.AddDays(-back), "/" + back));
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        Assert.Equal(3, store.Prune(keepDays: 7, today));
        Assert.Equal([today, today.AddDays(-1), today.AddDays(-6)], store.Days());
        // 0 keeps everything.
        Assert.Equal(0, store.Prune(keepDays: 0, today));
        Assert.Equal(3, store.Days().Count);
    }

    [Fact]
    public void Runs_Delete_And_Clear()
    {
        var store = new RunStore(_dir.File("runs"));
        var a = store.Save(new RunResult { Name = "A", Started = DateTimeOffset.Now });
        var b = store.Save(new RunResult { Name = "B", Started = DateTimeOffset.Now });
        store.Delete(a);
        Assert.Equal([b], store.List().Select(r => r.Id));
        Assert.Null(store.Load(a));
        store.Delete("../../escape");
        store.Clear();
        Assert.Empty(store.List());
    }
}
