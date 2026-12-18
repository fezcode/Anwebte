using Anwebte.Core.Soap;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop;

/// <summary>Picks the importer for a file's content: Postman JSON or WSDL.</summary>
public static class Importers
{
    public static ImportReport Import(string text, WorkspaceStore store) => PostmanImporter.ImportSafely(text, store);

    public static bool LooksLikeWsdl(string text)
    {
        var t = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return t.StartsWith('<') && t.Contains("definitions", StringComparison.Ordinal) && t.Contains("http://schemas.xmlsoap.org/wsdl/", StringComparison.Ordinal);
    }

    /// <summary>Imports a file: a WSDL reads its imports from files next to it (.wsdl and .xsd only); anything else is a Postman export.</summary>
    public static ImportReport ImportFile(string path, WorkspaceStore store) => Credentials.Guard(() => ImportFileCore(path, store));

    static ImportReport ImportFileCore(string path, WorkspaceStore store)
    {
        // A Bruno collection is a folder: its bruno.json (or the folder itself) stands for it.
        if (Directory.Exists(path)) return BrunoImporter.Import(path, store);
        if (Path.GetFileName(path).Equals("bruno.json", StringComparison.OrdinalIgnoreCase)) return BrunoImporter.Import(Path.GetDirectoryName(Path.GetFullPath(path))!, store);
        var text = File.ReadAllText(path);
        if (InsomniaImporter.LooksLikeInsomnia(text)) return InsomniaImporter.Import(text, store);
        if (OpenApi.OpenApiDocument.LooksLikeOpenApi(text))
        {
            if (new FileInfo(path).Length > OpenApi.OpenApiDocument.MaxBytes) throw new ImportException("The document is larger than 5 MB.");
            return OpenApi.OpenApiImporter.Import(OpenApi.OpenApiDocument.Load(path), store, path);
        }
        if (HarImporter.LooksLikeHar(text)) return HarImporter.Import(text, store, Path.GetFileNameWithoutExtension(path));
        if (!LooksLikeWsdl(text)) return Import(text, store);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var Load = WsdlLocations.FileLoader(dir);
        try { return WsdlImporter.Import(WsdlImporter.Read(text, Load), store); }
        catch (FormatException e) { throw new ImportException(e.Message, e); }
    }
}
