using Anwebte.Core.Model;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.Storage;

/// <summary>Examples live in "&lt;request slug&gt;.examples/&lt;example slug&gt;.piml" beside the request file.</summary>
public static class ExampleFiles
{
    public const string FolderSuffix = ".examples";

    public static string Write(ExampleSpec e)
    {
        var root = new PimlObject { { "anwebte", 1 }, { "name", new PimlString(e.Name) }, { "status", e.Status } };
        if (e.Reason.Length > 0) root.Add("reason", new PimlString(e.Reason));
        if (e.Headers.Count > 0) root.Add("headers", RowsToPiml(e.Headers));
        root.Add("language", new PimlString(e.Language));
        if (e.Body.Length > 0) PutExact(root, "body", e.Body);
        if (e.Request is { } req)
        {
            // Parts of the request that need a sidecar file (CRLF, trailing spaces…) are kept inside the example instead.
            var output = RequestFileCodec.Write(req, "x");
            PutExact(root, "request", output.Text);
            if (output.Sidecars.Count > 0)
            {
                var files = new PimlArray();
                foreach (var (name, content) in output.Sidecars)
                {
                    var f = new PimlObject { { "name", new PimlString(name) } };
                    PutExact(f, "content", content);
                    files.Add(f);
                }
                root.Add("request_files", files);
            }
        }
        return Piml.Piml.Write(root);
    }

    public static ExampleSpec Read(string slug, string text)
    {
        var root = Piml.Piml.Parse(text);
        var e = new ExampleSpec
        {
            Slug = slug,
            Name = Str(root, "name") ?? slug,
            Status = (int)(Long(root, "status") ?? 200),
            Reason = Str(root, "reason") ?? "",
            Headers = Rows(root, "headers"),
            Language = Str(root, "language") ?? "text",
            Body = Exact(root, "body") ?? "",
        };
        if (Exact(root, "request") is { Length: > 0 } req)
        {
            var files = Items(root, "request_files").Where(f => Str(f, "name") is not null)
                .ToDictionary(f => Str(f, "name")!, f => Exact(f, "content") ?? "", StringComparer.Ordinal);
            e.Request = RequestFileCodec.Read(req, name => files.GetValueOrDefault(name) ?? "");
        }
        return e;
    }
}
