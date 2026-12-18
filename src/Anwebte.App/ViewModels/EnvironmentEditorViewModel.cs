using System.Collections.ObjectModel;
using System.ComponentModel;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed partial class VariableRowViewModel : ObservableObject
{
    [ObservableProperty] bool _enabled = true;
    [ObservableProperty] string _key = "";
    [ObservableProperty] string _initial = "";
    [ObservableProperty] string _current = "";
    [ObservableProperty] bool _secret;
    [ObservableProperty] bool _reveal;
    [ObservableProperty] bool _isPlaceholder;

    public char MaskChar => Secret && !Reveal ? '•' : '\0';

    partial void OnSecretChanged(bool value) => OnPropertyChanged(nameof(MaskChar));
    partial void OnRevealChanged(bool value) => OnPropertyChanged(nameof(MaskChar));
}

/// <summary>
/// Edits an environment (or the workspace globals when env is null). Initial values and the secret flag are saved to
/// the workspace (secret values to the vault); current values go straight to local state, as in Postman.
/// </summary>
public sealed partial class EnvironmentEditorViewModel : ObservableObject
{
    readonly WorkspaceSession _session;
    readonly EnvironmentDef? _env;
    string _savedFingerprint = "";
    bool _loading;

    public EnvironmentEditorViewModel(WorkspaceSession session, EnvironmentDef? env)
    {
        _session = session;
        _env = env;
        _name = env?.Name ?? "Globals";
        Load();
    }

    public EnvironmentDef? Environment => _env;
    public bool IsGlobals => _env is null;
    public string Title => _env is null ? "Globals" : Name;
    public ObservableCollection<VariableRowViewModel> Rows { get; } = new();

    [ObservableProperty] string _name;
    [ObservableProperty] bool _isDirty;

    public bool IsActive => _env is not null && _session.ActiveEnvironment?.Slug == _env.Slug;

    string StateId => _env is null ? VariableScopes.GlobalsStateId : VariableScopes.EnvStateId(_env.Slug);
    string VaultKey(string key) => _env is null ? SecretKeys.Global(key) : SecretKeys.Env(_env.Slug, key);
    List<VariableDef> Source => _env?.Variables ?? _session.Workspace.Globals;

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(Title));
        Touch();
    }

    void Load()
    {
        _loading = true;
        foreach (var r in Rows) r.PropertyChanged -= RowChanged;
        Rows.Clear();
        _session.State.Current.TryGetValue(StateId, out var current);
        foreach (var v in Source)
        {
            var row = new VariableRowViewModel
            {
                Key = v.Key,
                Initial = v.Secret ? _session.Vault.Get(VaultKey(v.Key)) ?? "" : v.Value,
                Secret = v.Secret,
                Enabled = v.Enabled,
                Current = current is not null && current.TryGetValue(v.Key, out var c) ? c : "",
            };
            row.PropertyChanged += RowChanged;
            Rows.Add(row);
        }
        AddPlaceholder();
        _savedFingerprint = Fingerprint();
        _loading = false;
        IsDirty = false;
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
        if (e.PropertyName == nameof(VariableRowViewModel.Current))
        {
            WriteCurrent(row);
            return;
        }
        Touch();
    }

    void WriteCurrent(VariableRowViewModel row)
    {
        if (row.Key.Length == 0) return;
        if (!_session.State.Current.TryGetValue(StateId, out var current))
            _session.State.Current[StateId] = current = new Dictionary<string, string>(StringComparer.Ordinal);
        if (row.Current.Length == 0) current.Remove(row.Key);
        else current[row.Key] = row.Current;
        if (current.Count == 0) _session.State.Current.Remove(StateId);
        _session.SaveState();
    }

    public void ResetCurrentToInitial()
    {
        _session.State.Current.Remove(StateId);
        _session.SaveState();
        _loading = true;
        foreach (var r in Rows) r.Current = "";
        _loading = false;
    }

    public void Remove(VariableRowViewModel row)
    {
        if (row.IsPlaceholder) return;
        row.PropertyChanged -= RowChanged;
        Rows.Remove(row);
        Touch();
    }

    List<VariableDef> ToDefs() => Rows.Where(r => !r.IsPlaceholder && r.Key.Length > 0)
        .Select(r => new VariableDef(r.Key, r.Initial, r.Secret, r.Enabled)).ToList();

    string Fingerprint() => Name + "\u0000" + string.Join("\u0001", ToDefs().Select(d => $"{d.Key}\u0002{d.Value}\u0002{d.Secret}\u0002{d.Enabled}"));

    void Touch()
    {
        if (!_loading) IsDirty = Fingerprint() != _savedFingerprint;
    }

    public void Save()
    {
        var defs = ToDefs();
        if (_env is null)
        {
            _session.Workspace.Globals.Clear();
            _session.Workspace.Globals.AddRange(defs);
            _session.Store.SaveGlobals();
        }
        else
        {
            _env.Name = Name.Trim().Length > 0 ? Name.Trim() : _env.Name;
            _env.Variables = defs;
            _session.Store.SaveEnvironment(_env);
        }
        // Saved secrets read back as "" from the file; keep showing them from the vault.
        Load();
        Saved?.Invoke();
    }

    public event Action? Deleted;
    public event Action? Saved;

    public void Delete()
    {
        if (_env is null) return;
        if (_session.ActiveEnvironment?.Slug == _env.Slug) _session.ActiveEnvironment = null;
        _session.Store.DeleteEnvironment(_env);
        Deleted?.Invoke();
    }
}
