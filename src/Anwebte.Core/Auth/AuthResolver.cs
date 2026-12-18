using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;

namespace Anwebte.Core.Auth;

/// <summary>Finds a request's effective auth (walking inherit up the tree) and applies it.</summary>
public static class AuthResolver
{
    static readonly Dictionary<string, IAuthApplier> Appliers =
        new IAuthApplier[] { new BasicAuth(), new BearerAuth(), new ApiKeyAuth() }.ToDictionary(a => a.Type);

    public static IReadOnlyList<string> Types { get; } = ["inherit", "none", .. Appliers.Keys];

    public static void Register(IAuthApplier applier)
    {
        Appliers[applier.Type] = applier;
        if (!Types.Contains(applier.Type)) ((List<string>)Types).Add(applier.Type);
    }

    /// <summary>The auth that applies to <paramref name="item"/> and the path of the item that owns it (for vault keys).</summary>
    public static (AuthSpec Auth, string OwnerPath) Effective(WorkspaceItem item, AuthSpec? editing = null)
    {
        var auth = editing ?? item switch { RequestItem r => r.Spec.Auth, FolderItem f => f.Auth, _ => new AuthSpec() };
        if (auth.Type != "inherit") return (auth, item.RelativePath);
        foreach (var folder in item.Ancestors())
            if (folder.Auth.Type != "inherit") return (folder.Auth, folder.RelativePath);
        var root = item.Ancestors().LastOrDefault() ?? item as FolderItem;
        return (new AuthSpec { Type = "none" }, root?.RelativePath ?? item.RelativePath);
    }

    /// <summary>Field values with variables resolved and vaulted values filled in.</summary>
    public static Dictionary<string, string> Fields(AuthSpec auth, string ownerPath, SecretVault vault, Func<string, string> resolve)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in auth.Fields)
            fields[k] = resolve(v);
        foreach (var k in auth.VaultFields)
            if (!auth.Fields.ContainsKey(k)) fields[k] = resolve(vault.Get(SecretKeys.Auth(ownerPath, k)) ?? "");
        return fields;
    }

    public static void Apply(HttpRequestMessage message, RequestContext ctx, Func<string, string> resolve)
    {
        var auth = ctx.EffectiveAuth;
        if (!Appliers.TryGetValue(auth.Type, out var applier)) return;
        if (message.Headers.Contains("Authorization") && auth.Type is "basic" or "bearer") return;
        applier.Apply(message, Fields(auth, ctx.AuthOwnerPath, ctx.Vault, resolve));
    }
}
