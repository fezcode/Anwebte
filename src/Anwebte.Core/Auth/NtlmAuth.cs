using System.Net;

namespace Anwebte.Core.Auth;

/// <summary>Schemes the platform's own handler negotiates (NTLM/Negotiate): the engine sends through a handler holding these credentials.</summary>
public interface ICredentialAuth
{
    /// <summary>The credential to negotiate with, and a key that identifies it (so handlers can be reused per credential).</summary>
    (ICredentials Credentials, string Key) Credentials(IReadOnlyDictionary<string, string> fields);
}

/// <summary>NTLM / Negotiate through .NET's handler. With no username, the signed-in Windows account is used.</summary>
public sealed class NtlmAuth : IAuthApplier, ICredentialAuth
{
    public string Type => "ntlm";
    public string Label => "NTLM";

    public IReadOnlyList<AuthField> Fields { get; } =
    [
        new("username", "Username", AuthFieldKind.Text, Hint: "Leave empty to use your Windows sign-in"),
        new("password", "Password", AuthFieldKind.Secret),
        new("domain", "Domain", AuthFieldKind.Text),
        new("workstation", "Workstation", AuthFieldKind.Text),
    ];

    public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> fields) { }

    public (ICredentials Credentials, string Key) Credentials(IReadOnlyDictionary<string, string> f)
    {
        var user = f.GetValueOrDefault("username", "");
        if (user.Length == 0) return (CredentialCache.DefaultNetworkCredentials, "ntlm:default");
        var cred = new NetworkCredential(user, f.GetValueOrDefault("password", ""), f.GetValueOrDefault("domain", ""));
        var key = "ntlm:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{cred.Domain}\\{cred.UserName}:{cred.Password}")));
        return (cred, key);
    }
}
