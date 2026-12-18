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
    readonly string? _slug;
    EnvironmentDef? _env;
    string _savedFingerprint = "";
    bool _loading;

    public EnvironmentEditorViewModel(WorkspaceSession session, EnvironmentDef? env)
    {
        _session = session;
        _env = env;
        _slug = env?.Slug;
        _name = env?.Name ?? "Globals";
        Load();
    }

    /// <summary>The environment as the workspace holds it now (the model is replaced whenever the workspace reloads).</summary>
    public EnvironmentDef? Environment => Live();

    EnvironmentDef? Live()
    {
        if (_slug is null) return null;
        _env = _session.Workspace.Environments.FirstOrDefault(e => e.Slug == _slug) ?? _env;
        return _env;
    }
    public bool IsGlobals => _env is null;
    public string Title => _env is null ? "Globals" : Name;
    public ObservableCollection<VariableRowViewModel> Rows { get; } = new();

    [ObservableProperty] string _name;
    [ObservableProperty] bool _isDirty;

    public bool IsActive => _slug is not null && _session.ActiveEnvironment?.Slug == _slug;
    public bool CanMakeActive => _slug is not null && !IsActive;

    /// <summary>Makes this environment the one every send resolves {{variables}} from.</summary>
    public void MakeActive()
    {
        if (_slug is null) return;
        _session.ActiveEnvironment = _session.Workspace.Environments.FirstOrDefault(e => e.Slug == _slug);
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanMakeActive));
    }

    string StateId => _slug is null ? VariableScopes.GlobalsStateId : VariableScopes.EnvStateId(_slug);
    string VaultKey(string key) => _slug is null ? SecretKeys.Global(key) : SecretKeys.Env(_slug, key);
    List<VariableDef> Source => Live()?.Variables ?? (_slug is null ? _session.Workspace.Globals : []);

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
                Current = v.Secret
                    ? _session.Vault.Get(SecretKeys.Current(StateId, v.Key)) ?? ""
                    : current is not null && current.TryGetValue(v.Key, out var c) ? c : "",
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
        if (row.Secret)
        {
            // A secret's current value is as secret as its initial value: vault only.
            _session.Vault.Set(SecretKeys.Current(StateId, row.Key), row.Current.Length == 0 ? null : row.Current);
            _session.Try(_session.Vault.Save, "Could not save the vault");
            return;
        }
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
        _session.Vault.RemovePrefix(SecretKeys.Current(StateId, ""));
        _session.Try(_session.Vault.Save, "Could not save the vault");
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

    public bool Save()
    {
        var defs = ToDefs();
        var ok = _session.Try(() =>
        {
            if (_slug is null)
            {
                _session.Workspace.Globals.Clear();
                _session.Workspace.Globals.AddRange(defs);
                _session.Store.SaveGlobals();
                return;
            }
            var env = Live();
            if (env is null || !_session.Workspace.Environments.Contains(env))
            {
                // Deleted on disk meanwhile: write it back.
                env = new EnvironmentDef { Slug = _slug, Name = Name };
                _session.Workspace.Environments.Add(env);
                _env = env;
            }
            env.Name = Name.Trim().Length > 0 ? Name.Trim() : env.Name;
            env.Variables = defs;
            _session.Store.SaveEnvironment(env);
        }, $"Could not save {Title}");
        if (!ok) return false;
        // Saved secrets read back as "" from the file; keep showing them from the vault.
        Load();
        Saved?.Invoke();
        return true;
    }

    public event Action? Deleted;
    public event Action? Saved;

    public void Delete()
    {
        if (Live() is not { } env) return;
        if (_session.ActiveEnvironment?.Slug == env.Slug) _session.ActiveEnvironment = null;
        if (_session.Try(() => _session.Store.DeleteEnvironment(env), $"Could not delete {env.Name}")) Deleted?.Invoke();
    }
}
