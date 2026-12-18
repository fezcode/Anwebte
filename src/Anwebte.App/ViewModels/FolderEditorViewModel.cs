using Anwebte.Core.Model;
using Anwebte.Core.State;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>Collection or folder settings: auth inherited by its requests, variables, scripts and description.</summary>
public sealed partial class FolderEditorViewModel : ObservableObject
{
    readonly WorkspaceSession _session;
    readonly string _path;
    string _saved = "";
    bool _loading;

    public FolderEditorViewModel(WorkspaceSession session, FolderItem folder)
    {
        _session = session;
        _path = folder.RelativePath;
        Auth = new AuthEditorViewModel(session, () => Folder) { AllowInherit = folder is not CollectionItem };
        Auth.Changed += Touch;
        Variables.Changed += Touch;
        Load(folder);
    }

    FolderItem? Folder => _session.Workspace.Find(_path) as FolderItem;

    public string Title { get; private set; } = "";
    public bool IsCollection { get; private set; }
    public AuthEditorViewModel Auth { get; }
    public VariableTableViewModel Variables { get; } = new();

    [ObservableProperty] string _description = "";
    [ObservableProperty] string _preScript = "";
    [ObservableProperty] string _testScript = "";
    [ObservableProperty] bool _isDirty;
    [ObservableProperty] int _section;

    partial void OnDescriptionChanged(string value) => Touch();
    partial void OnPreScriptChanged(string value) => Touch();
    partial void OnTestScriptChanged(string value) => Touch();

    void Load(FolderItem folder)
    {
        _loading = true;
        Title = folder.Name;
        IsCollection = folder is CollectionItem;
        Description = folder.Description;
        PreScript = folder.Scripts.Pre;
        TestScript = folder.Scripts.Test;
        Auth.Load(folder.Auth, folder.RelativePath);
        Variables.Load(folder.Variables, k => _session.Vault.Get(SecretKeys.Var(folder.RelativePath, k)));
        _loading = false;
        _saved = Fingerprint();
        IsDirty = false;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IsCollection));
    }

    string Fingerprint()
    {
        var auth = Auth.ToSpec();
        return string.Join("\u0001", Description, PreScript, TestScript, auth.Type, string.Join(",", auth.Fields.Select(f => f.Key + "=" + f.Value)),
            string.Join(",", Variables.ToDefs().Select(v => $"{v.Key}={v.Value}/{v.Secret}/{v.Enabled}")));
    }

    void Touch()
    {
        if (!_loading) IsDirty = Fingerprint() != _saved;
    }

    public bool Save()
    {
        if (Folder is not { } folder)
        {
            _session.ReportError($"\"{Title}\" no longer exists in the workspace.");
            return false;
        }
        var ok = _session.Try(() =>
        {
            folder.Description = Description;
            folder.Scripts = new ScriptSet { Pre = PreScript, Test = TestScript };
            folder.Auth = Auth.ToSpec();
            folder.Variables = Variables.ToDefs();
            _session.Store.SaveFolder(folder);
        }, $"Could not save {Title}");
        if (ok) Load(folder);
        return ok;
    }
}
