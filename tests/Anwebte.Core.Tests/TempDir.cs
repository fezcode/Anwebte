namespace Anwebte.Core.Tests;

/// <summary>A scratch directory deleted on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "anwebte-tests", Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string relative) => System.IO.Path.Combine(Path, relative);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Reversible, non-secret protector for tests.</summary>
public sealed class FakeProtector : Anwebte.Core.State.ISecretProtector
{
    public byte[] Protect(byte[] plain) => plain.Select(b => (byte)(b ^ 0x5A)).ToArray();
    public byte[] Unprotect(byte[] cipher) => cipher.Select(b => (byte)(b ^ 0x5A)).ToArray();
}
