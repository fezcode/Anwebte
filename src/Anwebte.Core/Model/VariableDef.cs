namespace Anwebte.Core.Model;

/// <summary>A variable's initial value as stored in workspace files. Secret values live in the vault.</summary>
public sealed record VariableDef(string Key, string Value, bool Secret = false, bool Enabled = true);
