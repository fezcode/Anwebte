using System.Collections.ObjectModel;
using System.Globalization;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed record ScheduleRowViewModel(ScheduleDef Def, string When, string Last, bool LastPassed, bool HasRun, string CliCommand, bool IsRunning)
{
    public string Name => Def.Name;
    public bool Enabled => Def.Enabled;
    public string State => IsRunning ? "running" : Def.Enabled ? "on" : "off";
}

/// <summary>Scheduled runs: what runs when, how it last went, run now, turn on or off, and the CLI line for Task Scheduler.</summary>
public sealed partial class SchedulesPageViewModel : ObservableObject, IDisposable
{
    readonly WorkspaceSession _session;
    public ObservableCollection<ScheduleRowViewModel> Rows { get; } = new();
    public IReadOnlyList<CollectionItem> Collections => _session.Store.Workspace.Collections;
    public IReadOnlyList<EnvironmentDef?> Environments => [null, .. _session.Store.Workspace.Environments];

    [ObservableProperty] string _newName = "";
    [ObservableProperty] CollectionItem? _newCollection;
    [ObservableProperty] EnvironmentDef? _newEnvironment;
    [ObservableProperty] string _newEvery = "60";
    [ObservableProperty] string _newDailyAt = "";
    [ObservableProperty] string _message = "";

    public SchedulesPageViewModel(WorkspaceSession session)
    {
        _session = session;
        NewCollection = Collections.FirstOrDefault();
        session.Scheduler.Completed += Refresh;
        Refresh();
    }

    public void Dispose() => _session.Scheduler.Completed -= Refresh;

    public void Refresh()
    {
        Rows.Clear();
        foreach (var d in _session.State.Schedules) Rows.Add(Row(d));
    }

    ScheduleRowViewModel Row(ScheduleDef d)
    {
        var when = ScheduleClock.Parse(d.DailyAt) is { } at ? $"daily at {at:HH\\:mm}" : $"every {Math.Max(1, d.EveryMinutes)} minute{(d.EveryMinutes == 1 ? "" : "s")}";
        var last = _session.State.ScheduleRuns.TryGetValue(d.Name, out var r) ? r : null;
        var collection = Collections.FirstOrDefault(c => c.Slug == d.Collection);
        var env = d.Environment is { Length: > 0 } slug ? _session.Store.Workspace.Environments.FirstOrDefault(e => e.Slug == slug) : null;
        var cli = $"anwebte-cli run \"{_session.Workspace.Root}\" --collection \"{collection?.Name ?? d.Collection}\""
            + (d.Folder.Length > 0 ? $" --folder \"{d.Folder}\"" : "") + (env is not null ? $" --environment \"{env.Name}\"" : "") + " --reporters cli,junit";
        return new ScheduleRowViewModel(d, when, last is null ? "Not run yet" : $"{last.At.LocalDateTime:g} · {last.Summary}", last?.Passed ?? false, last is not null,
            cli, _session.Scheduler.IsRunning(d.Name));
    }

    public void Add()
    {
        Message = "";
        if (NewCollection is null) { Message = "Choose the collection to run."; return; }
        var name = NewName.Trim().Length > 0 ? NewName.Trim() : NewCollection.Name;
        if (_session.State.Schedules.Any(s => s.Name == name)) { Message = $"There is already a schedule named {name}."; return; }
        string? daily = null;
        if (NewDailyAt.Trim().Length > 0)
        {
            if (ScheduleClock.Parse(NewDailyAt) is not { } at) { Message = "The daily time is HH:mm, e.g. 02:00."; return; }
            daily = at.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        var every = 60;
        if (daily is null && (!int.TryParse(NewEvery, NumberStyles.None, CultureInfo.InvariantCulture, out every) || every < 1)) { Message = "The interval is a whole number of minutes."; return; }
        _session.State.Schedules.Add(new ScheduleDef(name, NewCollection.Slug, "", NewEnvironment?.Slug, every, daily));
        _session.SaveState();
        NewName = "";
        Refresh();
    }

    public async Task RunNowAsync(ScheduleRowViewModel row)
    {
        var task = _session.Scheduler.RunNowAsync(row.Name);
        Refresh();
        await task;
        Refresh();
    }

    public void Toggle(ScheduleRowViewModel row)
    {
        var i = _session.State.Schedules.FindIndex(s => s.Name == row.Name);
        if (i < 0) return;
        _session.State.Schedules[i] = row.Def with { Enabled = !row.Def.Enabled };
        _session.SaveState();
        Refresh();
    }

    public void Remove(ScheduleRowViewModel row)
    {
        _session.State.Schedules.RemoveAll(s => s.Name == row.Name);
        _session.State.ScheduleRuns.Remove(row.Name);
        _session.SaveState();
        Refresh();
    }
}
