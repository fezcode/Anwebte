using Anwebte.Core.Interop;
using Anwebte.Core.Model;
using Anwebte.Core.Paste;
using Anwebte.Core.Storage;

namespace Anwebte.Mock.Capture;

/// <summary>
/// Captured exchanges as requests of a collection or folder, each with its response as a saved example. Credentials are
/// moved out as in imports (auth into the vault, other credential values into secret collection variables); tunnels
/// (HTTPS seen only from outside) are left out.
/// </summary>
public static class CaptureImport
{
    public static ImportReport Save(IEnumerable<CapturedExchange> exchanges, FolderItem target, WorkspaceStore store)
    {
        var report = new ImportReport();
        WorkspaceItem? p = target;
        while (p is not null and not CollectionItem) p = p.Parent;
        var collection = (CollectionItem)p!;
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in exchanges.Where(e => !e.Tunnel))
        {
            var spec = new RequestSpec
            {
                Method = e.Method.ToUpperInvariant(), Url = e.Url, Params = CurlParser.QueryRows(e.Url),
                Headers = e.RequestHeaders.Where(h => !h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("Host", StringComparison.OrdinalIgnoreCase))
                    .Select(h => new KeyValueRow(h.Key, h.Value)).ToList(),
            };
            var requestType = e.RequestHeaders.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "";
            if (e.RequestBody.Length > 0)
            {
                // A multipart body becomes form rows (so credentials in it are moved out like any form field).
                if (Multipart(requestType, e.RequestBody) is { } rows) spec.Body = new RequestBody { Mode = BodyMode.FormData, FormData = rows };
                else CurlParser.ApplyBody(spec, requestType, e.RequestBody);
            }
            Credentials.Sift(spec, collection, secrets, report);
            var item = store.CreateRequest(target, CurlParser.NameFor(spec.Method, e.Url), spec);
            report.Requests++;
            if (e.Status > 0 && e.Error is null)
            {
                var type = e.ResponseHeaders.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "";
                var json = type.Contains("json", StringComparison.OrdinalIgnoreCase);
                var form = type.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);
                store.SaveExample(item, new ExampleSpec
                {
                    Name = $"Captured {e.Status}", Status = e.Status,
                    Headers = e.ResponseHeaders.Where(h => !Credentials.IsCredentialHeader(h.Key)).Select(h => new KeyValueRow(h.Key, h.Value)).ToList(),
                    Body = json ? Credentials.RedactJson(e.ResponseBody) : form ? Credentials.RedactForm(e.ResponseBody) : e.ResponseBody,
                    Language = json ? "json" : type.Contains("xml") ? "xml" : type.Contains("html") ? "html" : "text",
                });
                report.Examples++;
            }
        }
        if (secrets.Count > 0) store.SaveFolder(collection);
        return report;
    }

    /// <summary>Text fields and (empty) file fields of a multipart/form-data body; null when it is not one.</summary>
    static List<FormRow>? Multipart(string contentType, string body)
    {
        if (!contentType.Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase)) return null;
        var b = contentType.Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase))?[9..].Trim('"');
        if (string.IsNullOrEmpty(b)) return null;
        var rows = new List<FormRow>();
        foreach (var part in body.Split("--" + b))
        {
            var p = part.TrimStart('\r', '\n');
            if (p.Length == 0 || p.StartsWith("--", StringComparison.Ordinal)) continue;
            var split = p.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (split < 0) continue;
            var head = p[..split];
            var value = p[(split + 4)..];
            if (value.EndsWith("\r\n", StringComparison.Ordinal)) value = value[..^2];
            var disposition = head.Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Disposition", StringComparison.OrdinalIgnoreCase)) ?? "";
            string? Attr(string name) => System.Text.RegularExpressions.Regex.Match(disposition, @"(?<![A-Za-z])" + name + @"=""([^""]*)""") is { Success: true } m ? m.Groups[1].Value : null;
            if (Attr("name") is not { } field) continue;
            // A file's bytes are not kept: the row is there to pick the file again.
            rows.Add(Attr("filename") is not null ? new FormRow(field, "", FormRowKind.File) : new FormRow(field, value));
        }
        return rows;
    }
}
