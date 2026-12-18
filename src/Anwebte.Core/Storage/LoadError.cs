namespace Anwebte.Core.Storage;

/// <summary>A workspace file that could not be read. Paths use '/' and are relative to the workspace root.</summary>
public sealed record LoadError(string RelativePath, string Message, int? Line);
