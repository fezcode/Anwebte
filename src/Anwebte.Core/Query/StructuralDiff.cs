using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Anwebte.Core.Query;

public enum DiffMode { Json, Xml, Lines }

public enum DiffKind { Same, Added, Removed, Changed }

/// <summary>One difference at a path ($.a.b[2] for JSON, /a/b[2]/@id for XML).</summary>
public sealed record DiffEntry(string Path, DiffKind Kind, string? Left, string? Right);

public sealed record DiffLine(DiffKind Kind, string Text);

public sealed record DiffResult(DiffMode Mode, IReadOnlyList<DiffEntry> Entries, IReadOnlyList<DiffLine> Lines)
{
    public string Summary
    {
        get
        {
            int changed, added, removed;
            if (Mode == DiffMode.Lines)
            {
                changed = 0;
                added = Lines.Count(l => l.Kind == DiffKind.Added);
                removed = Lines.Count(l => l.Kind == DiffKind.Removed);
            }
            else
            {
                changed = Entries.Count(e => e.Kind == DiffKind.Changed);
                added = Entries.Count(e => e.Kind == DiffKind.Added);
                removed = Entries.Count(e => e.Kind == DiffKind.Removed);
            }
            var parts = new List<string>();
            if (changed > 0) parts.Add($"{changed} changed");
            if (added > 0) parts.Add($"{added} added");
            if (removed > 0) parts.Add($"{removed} removed");
            return parts.Count == 0 ? "No differences" : string.Join(", ", parts);
        }
    }
}

/// <summary>Compares two bodies structurally (JSON, XML) or line by line, skipping ignored paths.</summary>
public static class StructuralDiff
{
    const long MaxLineCells = 16_000_000;

    public static DiffResult Compare(string left, string right, string language, IEnumerable<string>? ignored = null)
    {
        var ignore = (ignored ?? []).Where(p => p.Trim().Length > 0).Select(ToRegex).ToList();
        bool Skip(string path) => ignore.Any(r => r.IsMatch(path));
        if (language == "json")
        {
            try
            {
                var a = JsonNode.Parse(left);
                var b = JsonNode.Parse(right);
                var entries = new List<DiffEntry>();
                Json("$", a, b, entries, Skip);
                return new DiffResult(DiffMode.Json, entries, []);
            }
            catch (JsonException) { }
        }
        else if (language == "xml")
        {
            try
            {
                var a = XDocument.Parse(left).Root;
                var b = XDocument.Parse(right).Root;
                var entries = new List<DiffEntry>();
                Xml(a, b, a is null ? "" : "/" + a.Name.LocalName, entries, Skip);
                return new DiffResult(DiffMode.Xml, entries, []);
            }
            catch (XmlException) { }
        }
        return new DiffResult(DiffMode.Lines, [], DiffLines(Split(left), Split(right)));
    }

    // ---- JSON ----

    static string Show(JsonNode? n) => n is null ? "null" : n.ToJsonString();

    static void Json(string path, JsonNode? a, JsonNode? b, List<DiffEntry> into, Func<string, bool> skip)
    {
        if (skip(path)) return;
        switch (a, b)
        {
            case (JsonObject oa, JsonObject ob):
                foreach (var (key, va) in oa)
                {
                    var p = path + Key(key);
                    if (ob.TryGetPropertyValue(key, out var vb)) Json(p, va, vb, into, skip);
                    else if (!skip(p)) into.Add(new DiffEntry(p, DiffKind.Removed, Show(va), null));
                }
                foreach (var (key, vb) in ob)
                    if (!oa.ContainsKey(key) && !skip(path + Key(key))) into.Add(new DiffEntry(path + Key(key), DiffKind.Added, null, Show(vb)));
                break;
            case (JsonArray xa, JsonArray xb):
                for (var i = 0; i < Math.Max(xa.Count, xb.Count); i++)
                {
                    var p = $"{path}[{i}]";
                    if (i >= xa.Count) { if (!skip(p)) into.Add(new DiffEntry(p, DiffKind.Added, null, Show(xb[i]))); }
                    else if (i >= xb.Count) { if (!skip(p)) into.Add(new DiffEntry(p, DiffKind.Removed, Show(xa[i]), null)); }
                    else Json(p, xa[i], xb[i], into, skip);
                }
                break;
            default:
                if (!JsonNode.DeepEquals(a, b)) into.Add(new DiffEntry(path, DiffKind.Changed, Show(a), Show(b)));
                break;
        }
    }

    static string Key(string key) => Regex.IsMatch(key, "^[A-Za-z_$][A-Za-z0-9_$]*$") ? "." + key : $"['{key.Replace("'", "\\'")}']";

    // ---- XML ----

    static void Xml(XElement? a, XElement? b, string path, List<DiffEntry> into, Func<string, bool> skip)
    {
        if (skip(path)) return;
        if (a is null || b is null)
        {
            if (a is not null) into.Add(new DiffEntry(path, DiffKind.Removed, a.ToString(SaveOptions.DisableFormatting), null));
            if (b is not null) into.Add(new DiffEntry(path, DiffKind.Added, null, b.ToString(SaveOptions.DisableFormatting)));
            return;
        }
        foreach (var attr in a.Attributes())
        {
            var p = $"{path}/@{attr.Name.LocalName}";
            var other = b.Attribute(attr.Name);
            if (skip(p)) continue;
            if (other is null) into.Add(new DiffEntry(p, DiffKind.Removed, attr.Value, null));
            else if (other.Value != attr.Value) into.Add(new DiffEntry(p, DiffKind.Changed, attr.Value, other.Value));
        }
        foreach (var attr in b.Attributes())
            if (a.Attribute(attr.Name) is null && !skip($"{path}/@{attr.Name.LocalName}"))
                into.Add(new DiffEntry($"{path}/@{attr.Name.LocalName}", DiffKind.Added, null, attr.Value));
        if (!a.HasElements && !b.HasElements)
        {
            if (a.Value != b.Value) into.Add(new DiffEntry(path, DiffKind.Changed, a.Value, b.Value));
            return;
        }
        var left = Indexed(a);
        var right = Indexed(b);
        foreach (var (name, el) in left) Xml(el, right.GetValueOrDefault(name), path + "/" + name, into, skip);
        foreach (var (name, el) in right)
            if (!left.ContainsKey(name)) Xml(null, el, path + "/" + name, into, skip);
    }

    /// <summary>Child elements keyed by name, with [n] for repeated names (b, b[2], b[3]).</summary>
    static Dictionary<string, XElement> Indexed(XElement e)
    {
        var counts = new Dictionary<string, int>();
        var result = new Dictionary<string, XElement>();
        foreach (var child in e.Elements())
        {
            var n = child.Name.LocalName;
            counts[n] = counts.GetValueOrDefault(n) + 1;
            result[counts[n] == 1 ? n : $"{n}[{counts[n]}]"] = child;
        }
        return result;
    }

    // ---- lines ----

    static string[] Split(string s) => s.Replace("\r\n", "\n").Split('\n');

    static List<DiffLine> DiffLines(string[] a, string[] b)
    {
        // Trim the common head and tail, then LCS on the middle.
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        var endA = a.Length;
        var endB = b.Length;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        var result = a.Take(start).Select(l => new DiffLine(DiffKind.Same, l)).ToList();
        var n = endA - start;
        var m = endB - start;
        if ((long)n * m > MaxLineCells)
        {
            result.AddRange(a.Skip(start).Take(n).Select(l => new DiffLine(DiffKind.Removed, l)));
            result.AddRange(b.Skip(start).Take(m).Select(l => new DiffLine(DiffKind.Added, l)));
        }
        else
        {
            var lcs = new int[n + 1, m + 1];
            for (var i = n - 1; i >= 0; i--)
                for (var j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[start + i] == b[start + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            int x = 0, y = 0;
            while (x < n && y < m)
            {
                if (a[start + x] == b[start + y]) { result.Add(new DiffLine(DiffKind.Same, a[start + x])); x++; y++; }
                else if (lcs[x + 1, y] >= lcs[x, y + 1]) result.Add(new DiffLine(DiffKind.Removed, a[start + x++]));
                else result.Add(new DiffLine(DiffKind.Added, b[start + y++]));
            }
            while (x < n) result.Add(new DiffLine(DiffKind.Removed, a[start + x++]));
            while (y < m) result.Add(new DiffLine(DiffKind.Added, b[start + y++]));
        }
        result.AddRange(a.Skip(endA).Select(l => new DiffLine(DiffKind.Same, l)));
        return result;
    }

    // ---- ignore patterns ----

    /// <summary>JSONPath-ish ($.a, $.items[*].id, $..updatedAt) or XML (/a/b, //id) pattern → regex over entry paths.</summary>
    static Regex ToRegex(string pattern)
    {
        var p = pattern.Trim();
        if (p.StartsWith('/'))
        {
            var xml = Regex.Escape(p).Replace("//", "(/.*)?/").Replace(@"\*", "[^/]+");
            return new Regex("^" + xml + "(/.*)?$", RegexOptions.Compiled);
        }
        if (!p.StartsWith('$')) p = "$." + p;
        var sb = new System.Text.StringBuilder("^");
        for (var i = 0; i < p.Length; i++)
        {
            if (p[i] == '.' && i + 1 < p.Length && p[i + 1] == '.') { sb.Append(@"((\.[^.\[]+)|(\[\d+\]))*\."); i++; }
            else if (p[i] == '[' && i + 2 < p.Length && p[i + 1] == '*' && p[i + 2] == ']') { sb.Append(@"\[\d+\]"); i += 2; }
            else if (p[i] == '*') sb.Append(@"[^.\[]+");
            else sb.Append(Regex.Escape(p[i].ToString()));
        }
        return new Regex(sb.Append(@"((\.|\[).*)?$").ToString(), RegexOptions.Compiled);
    }
}
