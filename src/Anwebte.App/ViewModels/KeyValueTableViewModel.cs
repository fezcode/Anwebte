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
public sealed class KeyValueTableViewModel
{
    bool _loading;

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
