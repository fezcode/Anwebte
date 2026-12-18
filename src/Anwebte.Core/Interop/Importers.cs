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
    public static ImportReport ImportFile(string path, WorkspaceStore store)
    {
        var text = File.ReadAllText(path);
        if (!LooksLikeWsdl(text)) return Import(text, store);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string Load(string location)
        {
            if (Uri.TryCreate(location, UriKind.Absolute, out var abs) && !abs.IsFile)
                throw new NotSupportedException($"{location} is on the network; import the WSDL from its URL to follow it.");
            var full = Path.GetFullPath(Path.Combine(dir, location));
            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (ext is not (".wsdl" or ".xsd" or ".xml")) throw new NotSupportedException($"{location} is not a .wsdl or .xsd file.");
            return File.ReadAllText(full);
        }
        try { return WsdlImporter.Import(WsdlImporter.Read(text, Load), store); }
        catch (FormatException e) { throw new ImportException(e.Message, e); }
    }
}
