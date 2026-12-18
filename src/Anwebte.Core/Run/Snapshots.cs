using System.Globalization;
using Anwebte.Core.Http;
using Anwebte.Core.Query;
using Anwebte.Core.Scripting;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.Run;

/// <summary>An approved response: later sends must match it, except for the ignored paths.</summary>
public sealed class Snapshot
{
    public int Status { get; set; }
    public string ContentType { get; set; } = "";
    public string Language { get; set; } = "text";
    public string Body { get; set; } = "";
    public List<string> Ignore { get; set; } = new();
    public DateTimeOffset Approved { get; set; }
}

/// <summary><c>&lt;request slug&gt;.snap.piml</c> beside the request file.</summary>
public static class SnapshotFiles
{
    public const string Suffix = ".snap.piml";

    public static string LanguageOf(string? contentType)
    {
        var ct = (contentType ?? "").ToLowerInvariant();
        return ct.Contains("json") ? "json" : ct.Contains("html") ? "html" : ct.Contains("xml") ? "xml" : "text";
    }

    public static Snapshot From(ResponseResult r, IEnumerable<string> ignore)
    {
        var type = r.Headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? r.Body?.ContentType ?? "";
        return new Snapshot
        {
            Status = r.Status ?? 0, ContentType = type, Language = LanguageOf(type),
            Body = r.Body is { IsBinary: false } b ? b.ReadText(50_000_000) : "",
            Ignore = ignore.Where(i => i.Trim().Length > 0).Select(i => i.Trim()).ToList(),
            Approved = DateTimeOffset.Now,
        };
    }

    public static string Write(Snapshot s)
    {
        var root = new PimlObject { { "anwebte", 1 }, { "status", s.Status } };
        if (s.ContentType.Length > 0) root.Add("content_type", new PimlString(s.ContentType));
        root.Add("language", new PimlString(s.Language));
        root.Add("approved", new PimlString(s.Approved.ToString("O", CultureInfo.InvariantCulture)));
        if (s.Ignore.Count > 0)
        {
            var list = new PimlArray();
            foreach (var i in s.Ignore) list.Add(new PimlString(i));
            root.Add("ignore", list);
        }
        PutExact(root, "body", s.Body);
        return Piml.Piml.Write(root);
    }

    public static Snapshot Read(string text)
    {
        var root = Piml.Piml.Parse(text);
        return new Snapshot
        {
            Status = (int)(Long(root, "status") ?? 0),
            ContentType = Str(root, "content_type") ?? "",
            Language = Str(root, "language") ?? "text",
            Approved = DateTimeOffset.TryParse(Str(root, "approved"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : default,
            Ignore = Strings(root, "ignore").ToList(),
            Body = Exact(root, "body") ?? "",
        };
    }
}

public static class SnapshotCheck
{
    public const string Name = "response matches snapshot";
    public const string SourceName = "snapshot";

    public static TestResult Evaluate(Snapshot snap, ResponseResult r, string? body = null)
    {
        TestResult Fail(string why) => new(Name, false, why, SourceName);
        if (r.Status != snap.Status) return Fail($"status {r.Status} now, {snap.Status} in the snapshot");
        var type = r.Headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? r.Body?.ContentType;
        var language = SnapshotFiles.LanguageOf(type);
        if (language != snap.Language) return Fail($"the response is {language} now; it was {snap.Language} in the snapshot");
        body ??= r.Body is { IsBinary: false } b ? b.ReadText(50_000_000) : "";
        var diff = StructuralDiff.Compare(snap.Body, body, language, snap.Ignore);
        var changes = diff.Mode == DiffMode.Lines
            ? diff.Lines.Where(l => l.Kind != DiffKind.Same).Take(5).Select(l => (l.Kind == DiffKind.Added ? "+ " : "- ") + l.Text)
            : diff.Entries.Where(e => e.Kind != DiffKind.Same).Take(5).Select(e => e.Kind switch
            {
                DiffKind.Added => $"{e.Path}: added {e.Right}",
                DiffKind.Removed => $"{e.Path}: removed (was {e.Left})",
                _ => $"{e.Path}: was {e.Left}, now {e.Right}",
            });
        var list = changes.ToList();
        return list.Count == 0 ? new TestResult(Name, true, null, SourceName) : Fail(diff.Summary + ": " + string.Join("; ", list));
    }
}
