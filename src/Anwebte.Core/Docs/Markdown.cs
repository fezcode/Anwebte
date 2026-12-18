using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Anwebte.Core.Docs;

/// <summary>
/// A small, safe Markdown to HTML converter for descriptions: headings, paragraphs, emphasis, inline and fenced code,
/// lists, links and tables. Everything is HTML-escaped first, so raw HTML shows as text; links are http(s), mailto or #.
/// </summary>
public static partial class Markdown
{
    public static string ToHtml(string markdown)
    {
        // NUL is the placeholder for code spans below: never taken from the input.
        var lines = markdown.Replace("\0", "").Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        var paragraph = new List<string>();
        void Flush()
        {
            if (paragraph.Count == 0) return;
            sb.Append("<p>").Append(Inline(string.Join(" ", paragraph.Select(l => l.Trim())))).Append("</p>\n");
            paragraph.Clear();
        }
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var t = line.Trim();
            if (t.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal); i++) code.Add(lines[i]);
                sb.Append("<pre><code>").Append(WebUtility.HtmlEncode(string.Join("\n", code))).Append("</code></pre>\n");
                continue;
            }
            if (t.Length == 0) { Flush(); continue; }
            if (Heading().Match(t) is { Success: true } h)
            {
                Flush();
                var level = h.Groups[1].Value.Length;
                sb.Append($"<h{level}>").Append(Inline(h.Groups[2].Value.Trim())).Append($"</h{level}>\n");
                continue;
            }
            if (Bullet().IsMatch(t) || Numbered().IsMatch(t))
            {
                Flush();
                var ordered = Numbered().IsMatch(t);
                sb.Append(ordered ? "<ol>" : "<ul>");
                for (; i < lines.Length && (ordered ? Numbered() : Bullet()).Match(lines[i].Trim()) is { Success: true } item; i++)
                    sb.Append("<li>").Append(Inline(item.Groups[1].Value.Trim())).Append("</li>");
                i--;
                sb.Append(ordered ? "</ol>\n" : "</ul>\n");
                continue;
            }
            if (t.StartsWith('|') && i + 1 < lines.Length && Separator().IsMatch(lines[i + 1].Trim()))
            {
                Flush();
                sb.Append("<table><thead><tr>");
                foreach (var cell in Cells(t)) sb.Append("<th>").Append(Inline(cell)).Append("</th>");
                sb.Append("</tr></thead><tbody>");
                for (i += 2; i < lines.Length && lines[i].Trim().StartsWith('|'); i++)
                {
                    sb.Append("<tr>");
                    foreach (var cell in Cells(lines[i].Trim())) sb.Append("<td>").Append(Inline(cell)).Append("</td>");
                    sb.Append("</tr>");
                }
                i--;
                sb.Append("</tbody></table>\n");
                continue;
            }
            paragraph.Add(line);
        }
        Flush();
        return sb.ToString();
    }

    static IEnumerable<string> Cells(string row) => row.Trim('|').Split('|').Select(c => c.Trim());

    /// <summary>Inline markup on escaped text: code spans first (their content stays literal), then links and emphasis.</summary>
    static string Inline(string text)
    {
        var codes = new List<string>();
        var s = CodeSpan().Replace(text, m => { codes.Add(WebUtility.HtmlEncode(m.Groups[1].Value)); return $"\u0000{codes.Count - 1}\u0000"; });
        s = WebUtility.HtmlEncode(s);
        s = Link().Replace(s, m =>
        {
            var label = m.Groups[1].Value;
            var url = WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
            var safe = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || url.StartsWith('#');
            return safe ? $"<a href=\"{WebUtility.HtmlEncode(url)}\" rel=\"noreferrer\">{label}</a>" : label;
        });
        s = Strong().Replace(s, "<strong>$1</strong>");
        s = Emphasis().Replace(s, "<em>$1</em>");
        return CodeToken().Replace(s, m => "<code>" + codes[int.Parse(m.Groups[1].Value)] + "</code>");
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^[-*+]\s+(.*)$")] private static partial Regex Bullet();
    [GeneratedRegex(@"^\d+[.)]\s+(.*)$")] private static partial Regex Numbered();
    [GeneratedRegex(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?$")] private static partial Regex Separator();
    [GeneratedRegex(@"`([^`]+)`")] private static partial Regex CodeSpan();
    [GeneratedRegex("\u0000(\\d+)\u0000")] private static partial Regex CodeToken();
    [GeneratedRegex(@"\[([^\]]+)\]\(((?:[^()\s]|\([^()\s]*\))+)\)")] private static partial Regex Link();
    [GeneratedRegex(@"\*\*([^*]+)\*\*")] private static partial Regex Strong();
    [GeneratedRegex(@"(?<![\w*])\*([^*\s][^*]*)\*(?![\w*])")] private static partial Regex Emphasis();
}
