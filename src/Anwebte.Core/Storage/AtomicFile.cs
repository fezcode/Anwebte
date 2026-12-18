using System.Text;

namespace Anwebte.Core.Storage;

/// <summary>Writes through a temp file and a rename so a crash never leaves half a file.</summary>
public static class AtomicFile
{
    static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteAllText(string path, string text) => Write(path, tmp => File.WriteAllText(tmp, text, Utf8NoBom));

    public static void WriteAllBytes(string path, byte[] bytes) => Write(path, tmp => File.WriteAllBytes(tmp, bytes));

    static void Write(string path, Action<string> writeTemp)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        writeTemp(tmp);
        // Another process (a virus scanner, a file watcher, an editor) may hold the file for a moment: wait it out briefly.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tmp, path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 8)
            {
                Thread.Sleep(25 * attempt);
            }
            catch
            {
                try { File.Delete(tmp); } catch (IOException) { }
                throw;
            }
        }
    }
}
