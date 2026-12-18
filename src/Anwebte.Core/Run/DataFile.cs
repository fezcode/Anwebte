using System.Text.Json;

namespace Anwebte.Core.Run;

public sealed class DataFileException(string message) : Exception(message);

/// <summary>Runner data: a CSV file (header row = variable names) or a JSON array of objects. Every value becomes a string.</summary>
public static class DataFile
{
    /// <summary>Reads <paramref name="path"/>; a relative path is looked up in the workspace's data folder, then its root.</summary>
    public static List<IReadOnlyDictionary<string, string>> Load(string path, string? workspaceRoot)
    {
        var candidates = Path.IsPathRooted(path) || workspaceRoot is null
            ? [path]
            : new[] { Path.Combine(workspaceRoot, "data", path), Path.Combine(workspaceRoot, path) };
        var file = candidates.FirstOrDefault(File.Exists)
            ?? throw new DataFileException($"The data file \"{path}\" was not found{(workspaceRoot is null || Path.IsPathRooted(path) ? "" : " in the workspace's data folder")}.");
        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new DataFileException($"Could not read the data file \"{path}\": {e.Message}"); }
        return Parse(text, Path.GetFileName(file));
    }

    public static List<IReadOnlyDictionary<string, string>> Parse(string text, string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return ext switch
        {
            ".csv" or ".tsv" => FromCsv(text, name, ext == ".tsv" ? '\t' : ','),
            ".json" => FromJson(text, name),
            _ => throw new DataFileException($"\"{name}\" is not a data file: use a .csv or .json file."),
        };
    }

    static List<IReadOnlyDictionary<string, string>> FromCsv(string text, string name, char delimiter)
    {
        List<List<string>> rows;
        try { rows = Csv.Parse(text, delimiter); }
        catch (Csv.CsvException e) { throw new DataFileException($"{name}: {e.Message}"); }
        rows = rows.Where(r => r.Any(c => c.Length > 0)).ToList();
        if (rows.Count == 0) return [];
        var header = rows[0].Select(h => h.Trim()).ToList();
        return rows.Skip(1).Select(r =>
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < header.Count; i++)
                if (header[i].Length > 0) d[header[i]] = i < r.Count ? r[i] : "";
            return (IReadOnlyDictionary<string, string>)d;
        }).ToList();
    }

    static List<IReadOnlyDictionary<string, string>> FromJson(string text, string name)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException e) { throw new DataFileException($"{name} is not valid JSON: {e.Message}"); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new DataFileException($"{name} must hold an array of objects, one per iteration.");
            var list = new List<IReadOnlyDictionary<string, string>>();
            var n = 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                n++;
                if (item.ValueKind != JsonValueKind.Object) throw new DataFileException($"{name}: item {n} is not an object.");
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in item.EnumerateObject())
                    d[p.Name] = p.Value.ValueKind switch
                    {
                        JsonValueKind.String => p.Value.GetString() ?? "",
                        JsonValueKind.Null => "",
                        _ => p.Value.GetRawText(),
                    };
                list.Add(d);
            }
            return list;
        }
    }
}
