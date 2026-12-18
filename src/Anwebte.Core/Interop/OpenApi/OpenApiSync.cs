using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;
using Piml;

namespace Anwebte.Core.Interop.OpenApi;

public sealed class SyncReport
{
    public int Updated { get; set; }
    public int Added { get; set; }
    public int Removed { get; set; }
    public int KeptEdits { get; set; }
    public List<string> Warnings { get; } = new();

    public string Summary() =>
        $"Synced: {Updated} updated, {Added} added, {Removed} marked removed; {KeptEdits} of your edits kept."
        + (Warnings.Count > 0 ? " " + string.Join(" ", Warnings.Distinct()) : "");
}

/// <summary>
/// Re-reads a collection's OpenAPI file and updates its requests in place. Each generated part of a request (method
/// and URL, query parameters, headers, path variables, body) is fingerprinted at import; a part still matching its
/// fingerprint was not edited and takes the new value, an edited part is kept. Scripts, checks, auth, descriptions and
/// examples are the user's and never change. New operations are added; missing ones are marked, never deleted.
/// </summary>
public static class OpenApiSync
{
    const string FileName = "_openapi.piml";
    public const string RemovedNote = "**Removed from the API** (it was not in the OpenAPI file at the last sync).";

    public sealed record Fingerprint(string Url, string Params, string Headers, string Path, string Body)
    {
        public static Fingerprint Of(RequestSpec s) => new(
            Hash(s.Method + " " + s.Url),
            Hash(JsonSerializer.Serialize(s.Params.Select(p => new[] { p.Key, p.Value }))),
            Hash(JsonSerializer.Serialize(s.Headers.Select(p => new[] { p.Key, p.Value }))),
            Hash(JsonSerializer.Serialize(s.PathVariables.Select(p => new[] { p.Key, p.Value }))),
            Hash(JsonSerializer.Serialize(new { s.Body.Mode, s.Body.Raw, U = s.Body.UrlEncoded.Select(p => new[] { p.Key, p.Value }), F = s.Body.FormData.Select(p => new[] { p.Key, p.Value, p.Kind.ToString() }) })));

        static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16].ToLowerInvariant();
    }

    /// <summary>A link that moves with the workspace when the file is inside it.</summary>
    public static string LinkFor(WorkspaceStore store, string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        var root = System.IO.Path.GetFullPath(store.Workspace.Root).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..].Replace('\\', '/') : full;
    }

    public static string? SourcePath(WorkspaceStore store, CollectionItem c) =>
        c.OpenApi.Length == 0 ? null : System.IO.Path.IsPathRooted(c.OpenApi) ? c.OpenApi : System.IO.Path.Combine(store.Workspace.Root, c.OpenApi);

    internal static FolderItem FolderFor(WorkspaceStore store, CollectionItem collection, string? tag, IReadOnlyDictionary<string, string> descriptions, ImportReport? report)
    {
        if (tag is null) return collection;
        if (collection.Children.OfType<FolderItem>().FirstOrDefault(f => f.Name == tag) is { } existing) return existing;
        var folder = store.CreateFolder(collection, tag);
        if (report is not null) report.Folders++;
        if (descriptions.TryGetValue(tag, out var d) && d.Length > 0) { folder.Description = d; store.SaveFolder(folder); }
        return folder;
    }

    public static Dictionary<string, Fingerprint> ReadFingerprints(WorkspaceStore store, CollectionItem c)
    {
        var file = System.IO.Path.Combine(store.DirOf(c), FileName);
        var result = new Dictionary<string, Fingerprint>(StringComparer.Ordinal);
        if (!File.Exists(file)) return result;
        try
        {
            var root = Piml.Piml.Parse(File.ReadAllText(file));
            if (root.TryGetValue("operations", out var ops) && ops is PimlArray a)
                foreach (var o in a.OfType<PimlObject>())
                {
                    string S(string k) => o.TryGetValue(k, out var v) && v is PimlString ps ? ps.Value : "";
                    result[S("operation")] = new Fingerprint(S("url"), S("params"), S("headers"), S("path"), S("body"));
                }
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException) { }
        return result;
    }

    public static void WriteFingerprints(WorkspaceStore store, CollectionItem c, IReadOnlyDictionary<string, Fingerprint> prints)
    {
        var a = new PimlArray();
        foreach (var (op, f) in prints.OrderBy(p => p.Key, StringComparer.Ordinal))
            a.Add(new PimlObject
            {
                { "operation", new PimlString(op) }, { "url", new PimlString(f.Url) }, { "params", new PimlString(f.Params) },
                { "headers", new PimlString(f.Headers) }, { "path", new PimlString(f.Path) }, { "body", new PimlString(f.Body) },
            });
        var root = new PimlObject { { "anwebte", 1 }, { "operations", a } };
        AtomicFile.WriteAllText(System.IO.Path.Combine(store.DirOf(c), FileName), Piml.Piml.Write(root));
    }

    public static SyncReport Sync(CollectionItem collection, WorkspaceStore store, OpenApiDocument doc) =>
        Credentials.Guard(() => SyncCore(collection, store, doc));

    static SyncReport SyncCore(CollectionItem collection, WorkspaceStore store, OpenApiDocument doc)
    {
        var api = OpenApiImporter.Generate(doc);
        var report = new SyncReport();
        report.Warnings.AddRange(api.Notes);
        var prints = ReadFingerprints(store, collection);
        var requests = collection.Descendants().OfType<RequestItem>().Where(r => r.Spec.Operation.Length > 0).ToList();
        var byOperation = requests.GroupBy(r => r.Spec.Operation).ToDictionary(g => g.Key, g => g.First());
        foreach (var op in api.Operations)
        {
            var fresh = Fingerprint.Of(op.Spec);
            if (!byOperation.TryGetValue(op.Spec.Operation, out var item))
            {
                var created = store.CreateRequest(FolderFor(store, collection, op.Tag, api.TagDescriptions, null), op.Name, op.Spec);
                foreach (var e in op.Examples) store.SaveExample(created, e);
                prints[op.Spec.Operation] = fresh;
                report.Added++;
                continue;
            }
            var spec = item.Spec;
            var was = prints.GetValueOrDefault(op.Spec.Operation);
            var now = Fingerprint.Of(spec);
            var next = was ?? now;
            var changed = false;
            // A part still as generated takes the new value; an edited part is kept (and stays "edited" next time).
            bool Take(string current, string? generated) => generated is not null && current == generated;
            if (Take(now.Url, was?.Url)) { changed |= now.Url != fresh.Url; spec.Method = op.Spec.Method; spec.Url = op.Spec.Url; next = next with { Url = fresh.Url }; } else report.KeptEdits++;
            if (Take(now.Params, was?.Params)) { changed |= now.Params != fresh.Params; spec.Params = op.Spec.Params; next = next with { Params = fresh.Params }; } else report.KeptEdits++;
            if (Take(now.Headers, was?.Headers)) { changed |= now.Headers != fresh.Headers; spec.Headers = op.Spec.Headers; next = next with { Headers = fresh.Headers }; } else report.KeptEdits++;
            if (Take(now.Path, was?.Path)) { changed |= now.Path != fresh.Path; spec.PathVariables = op.Spec.PathVariables; next = next with { Path = fresh.Path }; } else report.KeptEdits++;
            if (Take(now.Body, was?.Body)) { changed |= now.Body != fresh.Body; spec.Body = op.Spec.Body; next = next with { Body = fresh.Body }; } else report.KeptEdits++;
            if (spec.Description.StartsWith(RemovedNote, StringComparison.Ordinal))
            {
                spec.Description = spec.Description[RemovedNote.Length..].TrimStart('\n', '\r');
                changed = true;
            }
            prints[op.Spec.Operation] = next;
            if (changed) { store.Save(item); report.Updated++; }
        }
        var current = api.Operations.Select(o => o.Spec.Operation).ToHashSet(StringComparer.Ordinal);
        foreach (var r in requests.Where(r => !current.Contains(r.Spec.Operation)))
        {
            if (r.Spec.Description.StartsWith(RemovedNote, StringComparison.Ordinal)) continue;
            r.Spec.Description = RemovedNote + (r.Spec.Description.Length > 0 ? "\n\n" + r.Spec.Description : "");
            store.Save(r);
            report.Removed++;
        }
        WriteFingerprints(store, collection, prints);
        return report;
    }
}
