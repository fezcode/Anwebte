using System.Collections.ObjectModel;
using System.ComponentModel;
using Anwebte.Core.Model;

namespace Anwebte.App.ViewModels;

/// <summary>Variable rows (key, initial value, secret, enabled) with a trailing placeholder row; used by folder settings.</summary>
public sealed class VariableTableViewModel
{
    bool _loading;

    public ObservableCollection<VariableRowViewModel> Rows { get; } = new();

    public event Action? Changed;

    public void Load(IEnumerable<VariableDef> vars, Func<string, string?> secretValue)
    {
        _loading = true;
        foreach (var r in Rows) r.PropertyChanged -= RowChanged;
        Rows.Clear();
        foreach (var v in vars)
        {
            var row = new VariableRowViewModel { Key = v.Key, Initial = v.Secret ? secretValue(v.Key) ?? "" : v.Value, Secret = v.Secret, Enabled = v.Enabled };
            row.PropertyChanged += RowChanged;
            Rows.Add(row);
        }
        AddPlaceholder();
        _loading = false;
    }

    public List<VariableDef> ToDefs() => Rows.Where(r => !r.IsPlaceholder && r.Key.Length > 0)
        .Select(r => new VariableDef(r.Key, r.Initial, r.Secret, r.Enabled)).ToList();

    public void Remove(VariableRowViewModel row)
    {
        if (row.IsPlaceholder) return;
        row.PropertyChanged -= RowChanged;
        Rows.Remove(row);
        Changed?.Invoke();
    }

    void AddPlaceholder()
    {
        var p = new VariableRowViewModel { IsPlaceholder = true };
        p.PropertyChanged += RowChanged;
        Rows.Add(p);
    }

    void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_loading || sender is not VariableRowViewModel row) return;
        if (e.PropertyName is nameof(VariableRowViewModel.IsPlaceholder) or nameof(VariableRowViewModel.Reveal) or nameof(VariableRowViewModel.MaskChar)) return;
        if (row.IsPlaceholder && (row.Key.Length > 0 || row.Initial.Length > 0))
        {
            row.IsPlaceholder = false;
            AddPlaceholder();
        }
        Changed?.Invoke();
    }
}
