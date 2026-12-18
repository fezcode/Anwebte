using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;

namespace Anwebte.Core.Auth;

/// <summary>Finds a request's effective auth (walking inherit up the tree) and applies it.</summary>
public static class AuthResolver
{
    static readonly Dictionary<string, IAuthApplier> Registered =
        new IAuthApplier[] { new BasicAuth(), new BearerAuth(), new ApiKeyAuth(), new DigestAuth(), new NtlmAuth(), new OAuth1Auth(), new OAuth2Auth(), new HawkAuth(), new AwsSigV4Auth(), new EdgeGridAuth(), new JwtAuth(), new AsapAuth() }.ToDictionary(a => a.Type);

    /// <summary>The order schemes appear in the editor; unknown (plug-in) types come after these.</summary>
    public static readonly IReadOnlyList<string> DisplayOrder =
        ["basic", "bearer", "apikey", "digest", "oauth1", "oauth2", "hawk", "awsv4", "ntlm", "edgegrid", "jwt", "asap"];

    public static IEnumerable<IAuthApplier> Appliers => Registered.Values.OrderBy(Rank);

    public static IReadOnlyList<string> Types => ["inherit", "none", .. Appliers.Select(a => a.Type)];

    static int Rank(IAuthApplier a) => DisplayOrder.ToList().IndexOf(a.Type) is var i and >= 0 ? i : int.MaxValue;

    public static IAuthApplier? Get(string type) => Registered.GetValueOrDefault(type);

    public static string LabelOf(string type) => type switch
    {
        "inherit" => "Inherit from parent",
        "none" => "No auth",
        _ => Get(type)?.Label ?? type,
    };

    public static void Register(IAuthApplier applier) => Registered[applier.Type] = applier;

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

    /// <summary>Applies the effective auth; returns the scheme and its resolved fields (for handshakes and preflights), or nulls.</summary>
    public static (IAuthApplier? Applier, IReadOnlyDictionary<string, string> Fields) Apply(HttpRequestMessage message, RequestContext ctx, Func<string, string> resolve)
    {
        var auth = ctx.EffectiveAuth;
        var none = (null as IAuthApplier, (IReadOnlyDictionary<string, string>)new Dictionary<string, string>());
        if (!Registered.TryGetValue(auth.Type, out var applier)) return none;
        // A user-typed Authorization header wins over schemes that would write that header.
        if (message.Headers.Contains("Authorization") && auth.Type is not ("apikey" or "awsv4")) return none;
        var fields = Fields(auth, ctx.AuthOwnerPath, ctx.Vault, resolve);
        applier.Apply(message, fields);
        return (applier, fields);
    }
}
