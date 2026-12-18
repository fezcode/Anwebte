namespace Anwebte.Core.Http;

public enum ErrorKind { None, Dns, Refused, Tls, Timeout, Cancelled, Protocol, Other }

public sealed class ResponseResult
{
    public int? Status { get; init; }
    public string Reason { get; init; } = "";
    public Version? HttpVersion { get; init; }
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];
    public ResponseBody? Body { get; init; }
    public Timings Timings { get; init; } = Timings.Zero;
    public ErrorKind ErrorKind { get; init; }
    public string? ErrorMessage { get; init; }
    public string ResolvedUrl { get; init; } = "";
    public string Method { get; init; } = "";
    /// <summary>The request as it went out: method, URL and headers after variables and auth.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> RequestHeaders { get; init; } = [];

    public bool IsError => ErrorKind != ErrorKind.None;

    /// <summary>How many redirects were followed to get this response.</summary>
    public int Redirects { get; init; }
}
