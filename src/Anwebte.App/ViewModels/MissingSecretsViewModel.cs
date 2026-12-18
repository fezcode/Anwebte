using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed partial class MissingSecretRow(string vaultKey, string label) : ObservableObject
{
    public string VaultKey { get; } = vaultKey;
    public string Label { get; } = label;
    [ObservableProperty] string _value = "";
}

/// <summary>Secrets the workspace refers to that this computer's vault lacks (a fresh clone, a new machine).</summary>
public sealed class MissingSecretsViewModel
{
    readonly WorkspaceSession _session;

    public MissingSecretsViewModel(WorkspaceSession session)
    {
        _session = session;
        foreach (var m in session.MissingSecrets()) Rows.Add(new MissingSecretRow(m.VaultKey, m.Label));
    }

    public ObservableCollection<MissingSecretRow> Rows { get; } = new();

    public void Save()
    {
        foreach (var r in Rows.Where(r => r.Value.Length > 0)) _session.Vault.Set(r.VaultKey, r.Value);
        _session.Vault.Save();
    }
}
