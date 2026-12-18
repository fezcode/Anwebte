using System.Collections.ObjectModel;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public enum CompareStatus { Same, Different, Missing }

/// <summary>One key across the compared environments.</summary>
public sealed record CompareRow(string Key, IReadOnlyList<string> Values, CompareStatus Status)
{
    public string BrushKey => Status switch { CompareStatus.Missing => "StatusServerError", CompareStatus.Different => "StatusRedirect", _ => "MutedInk" };
    public string StatusText => Status switch { CompareStatus.Missing => "missing", CompareStatus.Different => "different", _ => "same" };
}

public sealed partial class CompareEnvironmentChoice(EnvironmentDef env, bool selected, Action changed) : ObservableObject
{
    public EnvironmentDef Environment { get; } = env;
    public string Name => Environment.Name;
    [ObservableProperty] bool _isSelected = selected;
    partial void OnIsSelectedChanged(bool value) => changed();
}

/// <summary>Side-by-side keys of 2–4 environments; missing and different values are flagged. Secret values are compared, never shown.</summary>
public sealed partial class EnvironmentCompareViewModel : ObservableObject
{
    public const int MaxColumns = 4;
    public const string Hidden = "••••";
    public const string Absent = "—";

    readonly WorkspaceSession _session;

    public EnvironmentCompareViewModel(WorkspaceSession session)
    {
        _session = session;
        var envs = session.Workspace.Environments;
        foreach (var e in envs)
            Choices.Add(new CompareEnvironmentChoice(e, Choices.Count < MaxColumns, Rebuild));
        Rebuild();
    }

    public ObservableCollection<CompareEnvironmentChoice> Choices { get; } = new();
    [ObservableProperty] IReadOnlyList<string> _columns = [];
    [ObservableProperty] IReadOnlyList<CompareRow> _rows = [];
    [ObservableProperty] bool _onlyDifferences;
    [ObservableProperty] string _note = "";

    partial void OnOnlyDifferencesChanged(bool value) => Rebuild();

    void Rebuild()
    {
        var picked = Choices.Where(c => c.IsSelected).Take(MaxColumns).Select(c => c.Environment).ToList();
        Columns = picked.Select(e => e.Name).ToList();
        Note = Choices.Count(c => c.IsSelected) > MaxColumns ? $"Showing the first {MaxColumns} selected environments." :
            picked.Count < 2 ? "Pick at least two environments to compare." : "";
        var keys = picked.SelectMany(e => e.Variables.Select(v => v.Key)).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
        var rows = new List<CompareRow>();
        foreach (var key in keys)
        {
            var cells = picked.Select(e => e.Variables.FirstOrDefault(v => v.Key == key) is { } v
                ? (Present: true, Secret: v.Secret, Value: v.Secret ? _session.Vault.Get(SecretKeys.Env(e.Slug, key)) ?? "" : v.Value)
                : (Present: false, Secret: false, Value: "")).ToList();
            var status = cells.Any(c => !c.Present) ? CompareStatus.Missing
                : cells.Select(c => (c.Secret, c.Value)).Distinct().Count() > 1 ? CompareStatus.Different : CompareStatus.Same;
            if (OnlyDifferences && status == CompareStatus.Same) continue;
            rows.Add(new CompareRow(key, cells.Select(c => !c.Present ? Absent : c.Secret ? Hidden : c.Value).ToList(), status));
        }
        Rows = rows;
    }
}
