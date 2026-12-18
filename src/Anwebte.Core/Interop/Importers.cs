using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop;

/// <summary>Picks the importer for a file's content.</summary>
public static class Importers
{
    public static ImportReport Import(string text, WorkspaceStore store) => PostmanImporter.ImportSafely(text, store);
}
