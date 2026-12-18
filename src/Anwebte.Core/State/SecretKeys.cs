namespace Anwebte.Core.State;

/// <summary>Vault key shapes. Paths use '/' and are relative to the workspace root, without extension.</summary>
public static class SecretKeys
{
    public static string Env(string envSlug, string key) => $"env/{envSlug}/{key}";
    public static string Global(string key) => $"globals/{key}";
    public static string Var(string itemRelPath, string key) => $"vars/{itemRelPath}/{key}";
    public static string Auth(string itemRelPath, string field) => $"auth/{itemRelPath}/{field}";

    /// <summary>This computer's current value of a secret variable (scope id as in LocalState, e.g. "env:local").</summary>
    public static string Current(string scopeId, string key) => $"current/{scopeId}/{key}";
}
