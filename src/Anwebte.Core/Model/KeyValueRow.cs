namespace Anwebte.Core.Model;

/// <summary>One row of a params, path, headers or urlencoded table.</summary>
public sealed record KeyValueRow(string Key, string Value, bool Enabled = true, string? Description = null);

public enum FormRowKind { Text, File }

/// <summary>One multipart form-data row; for <see cref="FormRowKind.File"/> the value is a path relative to the workspace root.</summary>
public sealed record FormRow(string Key, string Value, FormRowKind Kind = FormRowKind.Text, bool Enabled = true, string? Description = null);
