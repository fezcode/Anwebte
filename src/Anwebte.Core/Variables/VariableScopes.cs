using Anwebte.Core.Model;
using Anwebte.Core.State;

namespace Anwebte.Core.Variables;

public enum VariableScope { Global, Collection, Environment, Data, Local, Dynamic }

/// <summary>The five variable scopes Postman resolves from, highest precedence last in declaration.</summary>
public sealed class VariableScopes
{
    public Dictionary<string, string> Global { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Collection { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Data { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Local { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Of(VariableScope scope) => scope switch
    {
        VariableScope.Global => Global,
        VariableScope.Collection => Collection,
        VariableScope.Environment => Environment,
        VariableScope.Data => Data,
        VariableScope.Local => Local,
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    /// <summary>Lookup order: local, data, environment, collection, global.</summary>
    public static readonly VariableScope[] Precedence =
        [VariableScope.Local, VariableScope.Data, VariableScope.Environment, VariableScope.Collection, VariableScope.Global];

    public bool TryGet(string name, out string value, out VariableScope scope)
    {
        foreach (var s in Precedence)
        {
            if (Of(s).TryGetValue(name, out value!)) { scope = s; return true; }
        }
        value = "";
        scope = default;
        return false;
    }

    public static string GlobalsStateId => "globals";
    public static string EnvStateId(string envSlug) => "env:" + envSlug;
    public static string VarsStateId(string itemRelPath) => "vars:" + itemRelPath;

    /// <summary>Builds scopes for sending <paramref name="item"/>: initial values, then current values, secrets from the vault.</summary>
    public static VariableScopes Build(Workspace ws, WorkspaceItem item, EnvironmentDef? env, LocalState state, SecretVault vault)
    {
        var s = new VariableScopes();
        Fill(s.Global, ws.Globals, GlobalsStateId, SecretKeys.Global, state, vault);
        if (env is not null) Fill(s.Environment, env.Variables, EnvStateId(env.Slug), k => SecretKeys.Env(env.Slug, k), state, vault);
        var chain = (item as FolderItem is { } f ? new[] { f } : []).Concat(item.Ancestors()).Reverse();
        foreach (var folder in chain)
            Fill(s.Collection, folder.Variables, VarsStateId(folder.RelativePath), k => SecretKeys.Var(folder.RelativePath, k), state, vault);
        return s;
    }

    static void Fill(Dictionary<string, string> target, IEnumerable<VariableDef> vars, string stateId,
        Func<string, string> secretKey, LocalState state, SecretVault vault)
    {
        state.Current.TryGetValue(stateId, out var current);
        foreach (var v in vars)
        {
            if (!v.Enabled) continue;
            if (v.Secret)
            {
                // Secrets come only from the vault; with no value there, the variable stays undefined (and visibly unresolved).
                var secret = vault.Get(SecretKeys.Current(stateId, v.Key)) ?? vault.Get(secretKey(v.Key));
                if (secret is not null) target[v.Key] = secret;
                continue;
            }
            target[v.Key] = current is not null && current.TryGetValue(v.Key, out var cur) ? cur : v.Value;
        }
        if (current is null) return;
        foreach (var (k, v) in current)
            if (!target.ContainsKey(k) && !vars.Any(x => x.Key == k && !x.Enabled)) target[k] = v;
    }
}
