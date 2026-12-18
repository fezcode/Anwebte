using Anwebte.Core.State;

namespace Anwebte.App.ViewModels;

/// <summary>Secrets that belong to the app rather than a workspace: proxy password, certificate passphrases.</summary>
public static class AppVault
{
    public static SecretVault Load(AppPaths paths, ISecretProtector protector) =>
        SecretVault.Load(Path.Combine(paths.Root, "app-vault.bin"), protector);

    public const string ProxyPasswordKey = "proxy/password";
    public static string CertificatePassphraseKey(string host) => $"cert/{host}/passphrase";
}
