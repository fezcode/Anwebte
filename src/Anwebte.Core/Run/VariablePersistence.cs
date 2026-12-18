using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Run;

/// <summary>
/// Writes script variable changes as current values in local state (never into workspace files), and those of
/// variables marked secret into the vault. Local and data variables last only for the send.
/// </summary>
public static class VariablePersistence
{
    public static IReadOnlyList<string> Apply(IEnumerable<VariableChange> changes, Workspace ws, WorkspaceItem item, EnvironmentDef? env,
        LocalState state, SecretVault vault)
    {
        var warnings = new List<string>();
        foreach (var c in changes)
        {
            string stateId;
            IEnumerable<VariableDef> defs;
            switch (c.Scope)
            {
                case VariableScope.Global:
                    stateId = VariableScopes.GlobalsStateId;
                    defs = ws.Globals;
                    break;
                case VariableScope.Environment:
                    if (env is null)
                    {
                        var w = $"\"{c.Key}\" was set for this send only: no environment is selected ({c.Script}, line {c.Line}).";
                        if (!warnings.Contains(w)) warnings.Add(w);
                        continue;
                    }
                    stateId = VariableScopes.EnvStateId(env.Slug);
                    defs = env.Variables;
                    break;
                case VariableScope.Collection:
                    if (item.Collection is not { } collection) continue;
                    stateId = VariableScopes.VarsStateId(collection.RelativePath);
                    defs = collection.Variables;
                    break;
                default:
                    continue;
            }
            var secret = defs.Any(d => d.Key == c.Key && d.Secret);
            if (!state.Current.TryGetValue(stateId, out var current))
                state.Current[stateId] = current = new Dictionary<string, string>(StringComparer.Ordinal);
            if (secret)
            {
                vault.Set(SecretKeys.Current(stateId, c.Key), c.Value);
                current.Remove(c.Key);
            }
            else if (c.Value is null) current.Remove(c.Key);
            else current[c.Key] = c.Value;
        }
        return warnings;
    }
}
