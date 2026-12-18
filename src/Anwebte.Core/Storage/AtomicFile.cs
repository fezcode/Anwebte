using System.Text;

namespace Anwebte.Core.Storage;

/// <summary>Writes through a temp file and a rename so a crash never leaves half a file.</summary>
public static class AtomicFile
{
    static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteAllText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }
}
