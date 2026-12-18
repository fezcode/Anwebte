using System.Text;

namespace Anwebte.Core.Http;

/// <summary>A decoded response body, in memory when small, in a temp file above <see cref="SpoolThreshold"/>.</summary>
public sealed class ResponseBody : IDisposable
{
    public const int SpoolThreshold = 1024 * 1024;

    readonly byte[]? _bytes;

    internal ResponseBody(byte[]? bytes, string? filePath, long length, string? contentType, bool truncated)
    {
        _bytes = bytes;
        FilePath = filePath;
        Length = length;
        ContentType = contentType;
        Truncated = truncated;
        Charset = ContentDecoding.CharsetOf(contentType);
        IsBinary = ContentDecoding.LooksBinary(contentType, Head(8000));
    }

    public long Length { get; }
    public string? ContentType { get; }
    public Encoding? Charset { get; }
    public bool IsBinary { get; }
    public bool IsSpooled => FilePath is not null;
    public string? FilePath { get; }
    /// <summary>True when the body was cut at the request's max response size.</summary>
    public bool Truncated { get; }

    public Stream OpenRead() => _bytes is not null
        ? new MemoryStream(_bytes, writable: false)
        : new FileStream(FilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public string ReadText(int maxChars = int.MaxValue)
    {
        using var stream = OpenRead();
        using var reader = new StreamReader(stream, Charset ?? Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        if (maxChars == int.MaxValue) return reader.ReadToEnd();
        var buffer = new char[maxChars];
        var read = reader.ReadBlock(buffer, 0, maxChars);
        return new string(buffer, 0, read);
    }

    public byte[] Head(int count)
    {
        if (_bytes is not null) return _bytes.AsSpan(0, (int)Math.Min(count, _bytes.Length)).ToArray();
        if (FilePath is null || !File.Exists(FilePath)) return [];
        using var s = OpenRead();
        var buffer = new byte[Math.Min(count, Length)];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = s.Read(buffer, read, buffer.Length - read);
            if (n == 0) break;
            read += n;
        }
        return buffer[..read];
    }

    public void Dispose()
    {
        if (FilePath is null) return;
        try { File.Delete(FilePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static ResponseBody FromBytes(byte[] bytes, string? contentType) => new(bytes, null, bytes.Length, contentType, false);

    /// <summary>Wraps an existing file; it is deleted when the body is disposed.</summary>
    public static ResponseBody FromFile(string path, string? contentType) => new(null, path, new FileInfo(path).Length, contentType, false);

    public static ResponseBody FromText(string text, string contentType = "text/plain; charset=utf-8")
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new ResponseBody(bytes, null, bytes.Length, contentType, false);
    }
}
