namespace Anwebte.Core.Http;

/// <summary>The certificate a server presented, as far as the waterfall shows it.</summary>
public sealed record CertificateInfo(
    string Subject, string Issuer, DateTimeOffset NotBefore, DateTimeOffset NotAfter, IReadOnlyList<string> SubjectAltNames,
    string Thumbprint, IReadOnlyList<string> Chain, string PolicyErrors, string? Protocol = null);

/// <summary>One request/response exchange of a send: each redirect, a challenge answered, and the final response.</summary>
public sealed record Hop(
    string Method, string Url, int? Status, string Reason, IReadOnlyList<KeyValuePair<string, string>> Headers,
    Timings Timings, CertificateInfo? Certificate);
