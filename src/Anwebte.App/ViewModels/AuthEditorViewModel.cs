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

/// <summary>Edits an <see cref="AuthSpec"/>. Vaulted values are shown (and edited) like any other value.</summary>
public sealed partial class AuthEditorViewModel : ObservableObject
{
    readonly WorkspaceSession _session;
    readonly Func<WorkspaceItem?> _owner;
    bool _loading;
    AuthSpec _loaded = new();

    public AuthEditorViewModel(WorkspaceSession session, Func<WorkspaceItem?> owner)
    {
        _session = session;
        _owner = owner;
    }

    public event Action? Changed;

    public static IReadOnlyList<AuthTypeOption> Options { get; } =
    [
        new("inherit", "Inherit from parent"), new("none", "No auth"), new("basic", "Basic auth"),
        new("bearer", "Bearer token"), new("apikey", "API key"),
    ];

    public static string LabelOf(string type) => Options.FirstOrDefault(o => o.Type == type)?.Label ?? type;

    [ObservableProperty] string _type = "inherit";
    [ObservableProperty] string _username = "";
    [ObservableProperty] string _password = "";
    [ObservableProperty] string _token = "";
    [ObservableProperty] string _key = "";
    [ObservableProperty] string _value = "";
    [ObservableProperty] string _in = "header";

    public AuthTypeOption SelectedOption
    {
        get => Options.FirstOrDefault(o => o.Type == Type) ?? Options[0];
        set { if (value is not null) Type = value.Type; }
    }

    public bool IsInherit => Type == "inherit";
    public bool IsNone => Type == "none";
    public bool IsBasic => Type == "basic";
    public bool IsBearer => Type == "bearer";
    public bool IsApiKey => Type == "apikey";
    public bool PasswordInVault => RequestFileCodec.IsVaulted("password", Password);
    public bool TokenInVault => RequestFileCodec.IsVaulted("token", Token);
    public bool ValueInVault => RequestFileCodec.IsVaulted("value", Value);
    public bool AllowInherit { get; set; } = true;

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
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(IsInherit));
        OnPropertyChanged(nameof(IsNone));
        OnPropertyChanged(nameof(IsBasic));
        OnPropertyChanged(nameof(IsBearer));
        OnPropertyChanged(nameof(IsApiKey));
        OnPropertyChanged(nameof(InheritedFrom));
        Notify();
    }

    partial void OnUsernameChanged(string value) => Notify();
    partial void OnPasswordChanged(string value) { OnPropertyChanged(nameof(PasswordInVault)); Notify(); }
    partial void OnTokenChanged(string value) { OnPropertyChanged(nameof(TokenInVault)); Notify(); }
    partial void OnKeyChanged(string value) => Notify();
    partial void OnValueChanged(string value) { OnPropertyChanged(nameof(ValueInVault)); Notify(); }
    partial void OnInChanged(string value) => Notify();

    void Notify()
    {
        if (!_loading) Changed?.Invoke();
    }

    public void Load(AuthSpec auth, string ownerPath)
    {
        _loading = true;
        _loaded = auth.Clone();
        string Field(string name) => auth.Fields.TryGetValue(name, out var v) ? v
            : auth.VaultFields.Contains(name) ? _session.Vault.Get(SecretKeys.Auth(ownerPath, name)) ?? "" : "";
        Type = auth.Type;
        Username = Field("username");
        Password = Field("password");
        Token = Field("token");
        Key = Field("key");
        Value = Field("value");
        In = Field("in") is { Length: > 0 } i ? i : "header";
        _loading = false;
        OnPropertyChanged(nameof(InheritedFrom));
    }

    public AuthSpec ToSpec()
    {
        var a = new AuthSpec { Type = Type };
        void Put(string name, string value)
        {
            if (value.Length > 0) a.Fields[name] = value;
        }
        switch (Type)
        {
            case "basic": Put("username", Username); Put("password", Password); break;
            case "bearer": Put("token", Token); break;
            case "apikey": Put("key", Key); Put("value", Value); if (In != "header") a.Fields["in"] = In; break;
            case "inherit" or "none": break;
            default:
                foreach (var (k, v) in _loaded.Fields) a.Fields[k] = v;
                foreach (var k in _loaded.VaultFields) a.VaultFields.Add(k);
                break;
        }
        return a;
    }
}

/// <summary>"header"/"query" ↔ 0/1.</summary>
public sealed class InIndexConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly InIndexConverter Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value as string == "query" ? 1 : 0;
    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value is 1 ? "query" : "header";
}
