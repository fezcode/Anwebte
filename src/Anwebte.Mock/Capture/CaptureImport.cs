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
            if (e.RequestBody.Length > 0)
                CurlParser.ApplyBody(spec, e.RequestHeaders.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "", e.RequestBody);
            Credentials.Sift(spec, collection, secrets, report);
            var item = store.CreateRequest(target, CurlParser.NameFor(spec.Method, e.Url), spec);
            report.Requests++;
            if (e.Status > 0 && e.Error is null)
            {
                var type = e.ResponseHeaders.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "";
                var json = type.Contains("json", StringComparison.OrdinalIgnoreCase);
                store.SaveExample(item, new ExampleSpec
                {
                    Name = $"Captured {e.Status}", Status = e.Status,
                    Headers = e.ResponseHeaders.Where(h => !Credentials.IsCredentialHeader(h.Key)).Select(h => new KeyValueRow(h.Key, h.Value)).ToList(),
                    Body = json ? Credentials.RedactJson(e.ResponseBody) : e.ResponseBody,
                    Language = json ? "json" : type.Contains("xml") ? "xml" : type.Contains("html") ? "html" : "text",
                });
                report.Examples++;
            }
        }
        if (secrets.Count > 0) store.SaveFolder(collection);
        return report;
    }
}
