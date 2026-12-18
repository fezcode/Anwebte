using System.Collections.ObjectModel;
using Anwebte.Core.Auth;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed record AuthTypeOption(string Type, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One input of the selected scheme, built from its <see cref="AuthField"/>.</summary>
public sealed partial class AuthFieldRowViewModel(AuthField field) : ObservableObject
{
    public AuthField Field { get; } = field;
    public string Name => Field.Name;
    public string Label => Field.Label;
    public string? Hint => Field.Hint;
    public IReadOnlyList<string> Choices => Field.Choices ?? [];
    public bool IsSecret => Field.Kind == AuthFieldKind.Secret;
    public bool IsChoice => Field.Kind == AuthFieldKind.Choice;
    public bool IsBool => Field.Kind == AuthFieldKind.Bool;
    public bool IsMultiline => Field.Kind == AuthFieldKind.Multiline;
    public bool IsText => Field.Kind is AuthFieldKind.Text or AuthFieldKind.File;
    /// <summary>A literal secret: kept in the vault on save (a {{variable}} is not).</summary>
    public bool InVault => IsSecret && RequestFileCodec.IsVaulted(Name, Value);
    public char MaskChar => IsSecret && !Reveal ? '•' : '\0';

    [ObservableProperty] string _value = "";
    [ObservableProperty] bool _reveal;

    public bool BoolValue
    {
        get => Value == "true";
        set => Value = value ? "true" : "false";
    }

    partial void OnValueChanged(string value)
    {
        OnPropertyChanged(nameof(InVault));
        OnPropertyChanged(nameof(BoolValue));
    }

    partial void OnRevealChanged(bool value) => OnPropertyChanged(nameof(MaskChar));
}

/// <summary>Edits an <see cref="AuthSpec"/>; the rows come from the selected scheme's field list. Vaulted values are shown and edited like any other.</summary>
public sealed partial class AuthEditorViewModel : ObservableObject
{
    readonly WorkspaceSession _session;
    readonly Func<WorkspaceItem?> _owner;
    readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    bool _loading;
    AuthSpec _loaded = new();
    string _ownerPath = "";

    public AuthEditorViewModel(WorkspaceSession session, Func<WorkspaceItem?> owner)
    {
        _session = session;
        _owner = owner;
    }

    public event Action? Changed;

    public bool AllowInherit { get; set; } = true;

    public IReadOnlyList<AuthTypeOption> Options =>
        AuthResolver.Types.Where(t => AllowInherit || t != "inherit").Select(t => new AuthTypeOption(t, AuthResolver.LabelOf(t))).ToList();

    public static string LabelOf(string type) => AuthResolver.LabelOf(type);

    public ObservableCollection<AuthFieldRowViewModel> Rows { get; } = new();

    [ObservableProperty] string _type = "inherit";
    [ObservableProperty] OAuth2PanelViewModel? _oAuth2;

    public AuthTypeOption SelectedOption
    {
        get => Options.FirstOrDefault(o => o.Type == Type) ?? Options[0];
        set { if (value is not null) Type = value.Type; }
    }

    public bool IsInherit => Type == "inherit";
    public bool IsNone => Type == "none";
    public bool HasFields => Rows.Count > 0;

    public AuthFieldRowViewModel Row(string name) => Rows.First(r => r.Name == name);

    // Named accessors kept for the common schemes.
    string Get(string name) => Rows.FirstOrDefault(r => r.Name == name)?.Value ?? _values.GetValueOrDefault(name, "");
    void Set(string name, string value)
    {
        if (Rows.FirstOrDefault(r => r.Name == name) is { } row) row.Value = value;
        else _values[name] = value;
    }

    public string Username { get => Get("username"); set => Set("username", value); }
    public string Password { get => Get("password"); set => Set("password", value); }
    public string Token { get => Get("token"); set => Set("token", value); }
    public string Key { get => Get("key"); set => Set("key", value); }
    public string Value { get => Get("value"); set => Set("value", value); }
    public string In { get => Get("in") is { Length: > 0 } i ? i : "header"; set => Set("in", value); }
    public bool PasswordInVault => RequestFileCodec.IsVaulted("password", Password);
    public bool TokenInVault => RequestFileCodec.IsVaulted("token", Token);
    public bool ValueInVault => RequestFileCodec.IsVaulted("value", Value);

    public string InheritedFrom
    {
        get
        {
            var item = _owner();
            if (item?.Parent is null) return "No parent: requests in this collection without auth send none";
            var (auth, ownerPath) = AuthResolver.Effective(item.Parent);
            var owner = _session.Workspace.Find(ownerPath);
            return auth.Type == "none" ? "No auth is set on any parent folder" : $"Uses {LabelOf(auth.Type)} from {owner?.Name ?? ownerPath}";
        }
    }

    partial void OnTypeChanged(string value)
    {
        BuildRows();
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(IsInherit));
        OnPropertyChanged(nameof(IsNone));
        OnPropertyChanged(nameof(InheritedFrom));
        Notify();
    }

    void BuildRows()
    {
        foreach (var r in Rows) _values[r.Name] = r.Value;
        foreach (var r in Rows) r.PropertyChanged -= RowChanged;
        Rows.Clear();
        if (AuthResolver.Get(Type) is { } applier)
        {
            foreach (var f in applier.Fields)
            {
                var row = new AuthFieldRowViewModel(f) { Value = _values.TryGetValue(f.Name, out var v) && v.Length > 0 ? v : f.Default ?? "" };
                row.PropertyChanged += RowChanged;
                Rows.Add(row);
            }
        }
        OnPropertyChanged(nameof(HasFields));
        OAuth2 = Type == "oauth2" ? new OAuth2PanelViewModel(_session, () => _ownerPath, ResolvedFields) : null;
    }

    void RowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AuthFieldRowViewModel.Value)) return;
        OnPropertyChanged(nameof(PasswordInVault));
        OnPropertyChanged(nameof(TokenInVault));
        OnPropertyChanged(nameof(ValueInVault));
        Notify();
    }

    /// <summary>Current field values with {{variables}} resolved (for fetching OAuth tokens from the panel).</summary>
    IReadOnlyDictionary<string, string> ResolvedFields()
    {
        var scopes = _owner() is { } item ? _session.ScopesFor(item) : new Core.Variables.VariableScopes();
        return Rows.ToDictionary(r => r.Name, r => Core.Variables.VariableResolver.Resolve(r.Value, scopes).Text);
    }

    void Notify()
    {
        if (!_loading) Changed?.Invoke();
    }

    public void Load(AuthSpec auth, string ownerPath)
    {
        _loading = true;
        _loaded = auth.Clone();
        _ownerPath = ownerPath;
        _values.Clear();
        foreach (var (k, v) in auth.Fields) _values[k] = v;
        foreach (var k in auth.VaultFields)
            if (!auth.Fields.ContainsKey(k)) _values[k] = _session.Vault.Get(SecretKeys.Auth(ownerPath, k)) ?? "";
        foreach (var r in Rows) r.PropertyChanged -= RowChanged;
        Rows.Clear();
#pragma warning disable MVVMTK0034 // loading: set the field so OnTypeChanged (which resets fields) does not run
        _type = auth.Type;
#pragma warning restore MVVMTK0034
        BuildRows();
        OnPropertyChanged(nameof(Type));
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(IsInherit));
        OnPropertyChanged(nameof(IsNone));
        _loading = false;
        OnPropertyChanged(nameof(InheritedFrom));
    }

    public AuthSpec ToSpec()
    {
        var a = new AuthSpec { Type = Type };
        if (AuthResolver.Get(Type) is null)
        {
            // Unknown scheme (newer file): keep what was loaded untouched.
            if (Type == _loaded.Type)
            {
                foreach (var (k, v) in _loaded.Fields) a.Fields[k] = v;
                foreach (var k in _loaded.VaultFields) a.VaultFields.Add(k);
            }
            return a;
        }
        foreach (var r in Rows)
        {
            // Defaults are not written, so files stay short and future default changes apply.
            if (r.Value.Length == 0 || (r.Field.Default is { } d && r.Value == d && r.Field.Kind is AuthFieldKind.Choice or AuthFieldKind.Bool)) continue;
            a.Fields[r.Name] = r.Value;
        }
        return a;
    }
}

/// <summary>"inherit"/"header" ↔ index helpers kept for older bindings.</summary>
public sealed class InIndexConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly InIndexConverter Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value as string == "query" ? 1 : 0;
    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value is 1 ? "query" : "header";
}
