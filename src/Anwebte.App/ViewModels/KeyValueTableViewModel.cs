using System.Collections.ObjectModel;
using System.ComponentModel;
using Anwebte.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed partial class KeyValueRowViewModel : ObservableObject
{
    [ObservableProperty] bool _enabled = true;
    [ObservableProperty] string _key = "";
    [ObservableProperty] string _value = "";
    [ObservableProperty] string _description = "";
    [ObservableProperty] bool _isPlaceholder;
    [ObservableProperty] bool _isFile;

    public KeyValueRow ToRow() => new(Key, Value, Enabled, Description.Length == 0 ? null : Description);
    public FormRow ToFormRow() => new(Key, Value, IsFile ? FormRowKind.File : FormRowKind.Text, Enabled, Description.Length == 0 ? null : Description);
}

/// <summary>An editable key/value table with a trailing empty row that becomes real when typed into.</summary>
public sealed partial class KeyValueTableViewModel : ObservableObject
{
    bool _loading;
    bool _bulkSync;
    /// <summary>The rows as they were when bulk mode opened (or the table was reloaded); text lines are matched against these.</summary>
    List<FormRow> _bulkBase = [];

    /// <summary>Shows the rows as text, one <c>key: value</c> per line; a leading <c>//</c> disables a row.</summary>
    [ObservableProperty] bool _isBulk;
    [ObservableProperty] string _bulkText = "";
    /// <summary>Why bulk mode could not open (a value spans lines), or empty.</summary>
    [ObservableProperty] string _bulkUnavailable = "";

    partial void OnIsBulkChanged(bool value)
    {
        if (!value) return;
        var rows = Rows.Where(r => !r.IsPlaceholder).Select(r => r.ToFormRow()).ToList();
        if (rows.FirstOrDefault(r => r.Value.Contains('\n') || r.Value.Contains('\r')) is { } multi)
        {
            BulkUnavailable = $"\"{multi.Key}\" has a value of more than one line, which bulk edit cannot show; edit it in the table.";
            IsBulk = false;
            return;
        }
        BulkUnavailable = "";
        SyncBulkText(rows);
    }

    void SyncBulkText(List<FormRow> rows)
    {
        _bulkBase = rows;
        _bulkSync = true;
        BulkText = ToBulk(rows);
        _bulkSync = false;
    }

    partial void OnBulkTextChanged(string value)
    {
        if (_bulkSync || !IsBulk) return;
        // Descriptions and file flags have no place in the text. Each line takes them from the row it came from:
        // the same key if there is one, else the row at the same position (so fixing a key's spelling keeps them).
        var parsed = FromBulk(value).ToList();
        var used = new bool[_bulkBase.Count];
        var origins = new FormRow?[parsed.Count];
        for (var i = 0; i < parsed.Count; i++)
        {
            var k = _bulkBase.FindIndex(b => b.Key == parsed[i].Key);
            if (k >= 0 && !used[k]) { used[k] = true; origins[i] = _bulkBase[k]; }
        }
        for (var i = 0; i < parsed.Count; i++)
            if (origins[i] is null && i < _bulkBase.Count && !used[i]) { used[i] = true; origins[i] = _bulkBase[i]; }
        _bulkSync = true;
        LoadRows(parsed.Select((r, i) => new KeyValueRowViewModel
        {
            Key = r.Key, Value = r.Value, Enabled = r.Enabled,
            Description = origins[i]?.Description ?? "", IsFile = origins[i]?.Kind == FormRowKind.File,
        }));
        _bulkSync = false;
        Changed?.Invoke();
    }

    public static string ToBulk(IEnumerable<FormRow> rows) => string.Join("\n", rows.Select(r =>
        (r.Enabled ? "" : "// ") + r.Key + ":" + (r.Value.Length > 0 ? " " + r.Value : "")));

    /// <summary>One row per non-blank line. The key ends at the first ": " (so keys may hold a colon); the value keeps its spaces.</summary>
    public static IEnumerable<FormRow> FromBulk(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0) continue;
            var enabled = true;
            if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                enabled = false;
                line = line.TrimStart()[2..];
                if (line.StartsWith(' ')) line = line[1..];
                if (line.Trim().Length == 0) continue;
            }
            string key, value;
            var sep = line.IndexOf(": ", StringComparison.Ordinal);
            if (sep >= 0) { key = line[..sep]; value = line[(sep + 2)..]; }
            else if (line.EndsWith(':')) { key = line[..^1]; value = ""; }
            else if (line.IndexOf(':') is var c and >= 0) { key = line[..c]; value = line[(c + 1)..]; }
            else { key = line; value = ""; }
            yield return new FormRow(key.Trim(), value, FormRowKind.Text, enabled, null);
        }
    }

    public KeyValueTableViewModel(bool allowAdd = true)
    {
        AllowAdd = allowAdd;
        if (allowAdd) AddPlaceholder();
    }

    public bool AllowAdd { get; }
    public ObservableCollection<KeyValueRowViewModel> Rows { get; } = new();

    /// <summary>Raised after any user edit (not during <see cref="Load"/>).</summary>
    public event Action? Changed;

    public int EnabledCount => Rows.Count(r => !r.IsPlaceholder && r.Enabled && r.Key.Length > 0);

    public void Load(IEnumerable<KeyValueRow> rows) => LoadRows(rows.Select(r => new KeyValueRowViewModel
    {
        Key = r.Key, Value = r.Value, Enabled = r.Enabled, Description = r.Description ?? "",
    }));

    public void LoadForm(IEnumerable<FormRow> rows) => LoadRows(rows.Select(r => new KeyValueRowViewModel
    {
        Key = r.Key, Value = r.Value, Enabled = r.Enabled, Description = r.Description ?? "", IsFile = r.Kind == FormRowKind.File,
    }));

    void LoadRows(IEnumerable<KeyValueRowViewModel> rows)
    {
        _loading = true;
        foreach (var r in Rows) r.PropertyChanged -= RowChanged;
        Rows.Clear();
        foreach (var r in rows)
        {
            r.PropertyChanged += RowChanged;
            Rows.Add(r);
        }
        if (AllowAdd) AddPlaceholder();
        _loading = false;
        if (IsBulk && !_bulkSync) SyncBulkText(Rows.Where(r => !r.IsPlaceholder).Select(r => r.ToFormRow()).ToList());
    }

    public List<KeyValueRow> ToRows() => Rows.Where(r => !r.IsPlaceholder).Select(r => r.ToRow()).ToList();
    public List<FormRow> ToFormRows() => Rows.Where(r => !r.IsPlaceholder).Select(r => r.ToFormRow()).ToList();

    public void Remove(KeyValueRowViewModel row)
    {
        if (row.IsPlaceholder) return;
        row.PropertyChanged -= RowChanged;
        Rows.Remove(row);
        Changed?.Invoke();
    }

    void AddPlaceholder()
    {
        var p = new KeyValueRowViewModel { IsPlaceholder = true };
        p.PropertyChanged += RowChanged;
        Rows.Add(p);
    }

    void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_loading || sender is not KeyValueRowViewModel row || e.PropertyName == nameof(KeyValueRowViewModel.IsPlaceholder)) return;
        if (row.IsPlaceholder)
        {
            if (row.Key.Length == 0 && row.Value.Length == 0 && row.Description.Length == 0) return;
            row.IsPlaceholder = false;
            AddPlaceholder();
        }
        Changed?.Invoke();
    }
}

/// <summary>bool ↔ 0/1 for two-item combo boxes.</summary>
public sealed class BoolIndexConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly BoolIndexConverter Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value is true ? 1 : 0;
    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value is 1;
}
