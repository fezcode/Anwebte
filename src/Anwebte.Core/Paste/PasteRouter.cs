using Anwebte.Core.Model;

namespace Anwebte.Core.Paste;

public enum PasteKind { Curl, Har, RawHttp }

/// <summary>A pasted request: what it was, the request, and what was taken out of it (credentials, cookies).</summary>
public sealed record PasteResult(PasteKind Kind, RequestSpec Spec, int MovedCredentials, IReadOnlyList<string> Cookies,
    IReadOnlyList<string> DroppedHeaders, int HarEntries = 0)
{
    public string KindLabel => Kind switch { PasteKind.Curl => "cURL command", PasteKind.Har => "HAR entry", _ => "raw HTTP request" };
}

/// <summary>Turns pasted text into a request: cURL, then HAR, then raw HTTP. Anything else is left as typed (null).</summary>
public static class PasteRouter
{
    public static PasteResult? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (CurlParser.LooksLikeCurl(text))
            return CurlParser.ParseWithReport(text) is { } c ? From(PasteKind.Curl, c) : null;
        if (HarParser.Parse(text) is { } har)
            return From(PasteKind.Har, CurlParser.Sift(har.Spec)) with { HarEntries = har.Entries };
        if (RawHttpParser.Parse(text) is { } raw)
            return From(PasteKind.RawHttp, CurlParser.Sift(raw));
        return null;
    }

    static PasteResult From(PasteKind kind, CurlParseResult r) => new(kind, r.Spec, r.MovedCredentials, r.Cookies, r.DroppedHeaders);
}
