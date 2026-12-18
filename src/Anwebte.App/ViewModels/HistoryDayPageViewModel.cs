using System.Globalization;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.App.ViewModels;

public sealed record HistoryRow(HistoryEntry Entry)
{
    public string Method => Entry.Method;
    public string Url => Entry.Url;
    public string StatusText => Entry.Status?.ToString(CultureInfo.InvariantCulture) ?? "Error";
    public string StatusBrushKey => Entry.Status switch { null => "StatusServerError", < 300 => "StatusOk", < 400 => "StatusRedirect", < 500 => "StatusClientError", _ => "StatusServerError" };
    public string TimeText => Entry.At.LocalDateTime.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
    public string DurationText => ResponseViewModel.FormatTime(TimeSpan.FromMilliseconds(Entry.TotalMs));
}

/// <summary>One day of history; an entry can be saved as a request to send again.</summary>
public sealed class HistoryDayPageViewModel
{
    readonly WorkspaceSession _session;
    readonly Func<RequestItem, RequestTabViewModel> _open;

    public HistoryDayPageViewModel(WorkspaceSession session, DateOnly day, Func<RequestItem, RequestTabViewModel> open)
    {
        _session = session;
        _open = open;
        Day = day;
        Entries = new System.Collections.ObjectModel.ObservableCollection<HistoryRow>(session.History.Day(day).Reverse().Select(e => new HistoryRow(e)));
    }

    /// <summary>The day has nothing left to show (its last entry or the whole day was deleted).</summary>
    public event Action? Emptied;

    public void DeleteEntry(HistoryRow row)
    {
        _session.DeleteHistoryEntry(Day, row.Entry);
        Entries.Remove(row);
        if (Entries.Count == 0) Emptied?.Invoke();
    }

    public void DeleteDay()
    {
        _session.DeleteHistoryDay(Day);
        Entries.Clear();
        Emptied?.Invoke();
    }

    public DateOnly Day { get; }
    public string Title => Day == DateOnly.FromDateTime(DateTime.Now) ? "History · Today" : $"History · {Day.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}";
    public System.Collections.ObjectModel.ObservableCollection<HistoryRow> Entries { get; }

    /// <summary>Saves the entry as a new request in a "History" collection and opens it.</summary>
    public RequestTabViewModel SaveAsRequest(HistoryRow row)
    {
        var spec = row.Entry.Request.Clone();
        var path = Uri.TryCreate(row.Entry.Url, UriKind.Absolute, out var u) ? u.AbsolutePath : row.Entry.Url;
        var name = $"{row.Entry.Method} {path}".Trim();
        RequestItem? item = null;
        _session.Try(() =>
        {
            var coll = _session.Workspace.Collections.FirstOrDefault(c => c.Name == "History") ?? _session.Store.CreateCollection("History");
            item = _session.Store.CreateRequest(coll, name, spec);
        }, "Could not save the request");
        return item is null ? throw new InvalidOperationException("Saving failed") : _open(item);
    }
}
