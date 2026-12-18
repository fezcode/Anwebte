using System.Text.RegularExpressions;
using Anwebte.Core.Model;

namespace Anwebte.Core.Paste;

/// <summary>Reads a raw HTTP/1.x request (request line, headers, blank line, body), as copied from a proxy or DevTools.</summary>
public static partial class RawHttpParser
{
    [GeneratedRegex(@"^([A-Z][A-Z0-9_-]*)\s+(\S+)(?:\s+HTTP/\d(?:\.\d)?)?\s*$")]
    private static partial Regex RequestLine();

    [GeneratedRegex(@"^[!#$%&'*+.^_`|~0-9A-Za-z-]+$")]
    private static partial Regex Token();

    public static RequestSpec? Parse(string text)
    {
        var normalized = text.Replace("\r\n", "\n").TrimStart('\n', ' ', '\t');
        var split = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        var head = split < 0 ? normalized.TrimEnd('\n') : normalized[..split];
        var body = split < 0 ? "" : normalized[(split + 2)..].TrimEnd('\n');
        var lines = head.Split('\n');
        var m = RequestLine().Match(lines[0]);
        if (!m.Success) return null;
        // A request line alone could be prose; it must look like HTTP: a version, or headers after it.
        if (!lines[0].Contains(" HTTP/", StringComparison.Ordinal) && lines.Length < 2) return null;

        var headers = new List<KeyValueRow>();
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || !Token().IsMatch(line[..colon])) return null;
            headers.Add(new KeyValueRow(line[..colon], line[(colon + 1)..].Trim()));
        }

        var target = m.Groups[2].Value;
        string url;
        if (Uri.TryCreate(target, UriKind.Absolute, out var abs) && (abs.Scheme == "http" || abs.Scheme == "https")) url = target;
        else if (target.StartsWith('/') && headers.FirstOrDefault(h => h.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) is { Value.Length: > 0 } host)
        {
            // Without a scheme, port 80 means plain HTTP; everything else is taken as HTTPS.
            var plain = host.Value.EndsWith(":80", StringComparison.Ordinal);
            url = (plain ? "http://" + host.Value[..^3] : "https://" + host.Value) + target;
        }
        else return null;

        var spec = new RequestSpec { Method = m.Groups[1].Value, Url = url, Params = CurlParser.QueryRows(url) };
        spec.Headers = headers.Where(h => !h.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)
                                          && !h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                                          && !h.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase)).ToList();
        if (body.Length > 0)
        {
            var contentType = headers.LastOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value ?? "";
            CurlParser.ApplyBody(spec, contentType, body);
        }
        spec.Name = CurlParser.NameFor(spec.Method, url);
        return spec;
    }
}
