using System.Text;

namespace Anwebte.Core.Run;

/// <summary>RFC 4180 CSV: quoted fields with doubled quotes, embedded delimiters and newlines, CRLF or LF, an optional BOM.</summary>
public static class Csv
{
    public sealed class CsvException(string message) : FormatException(message);

    public static List<List<string>> Parse(string text, char delimiter = ',')
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var i = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
        var line = 1;
        var quoted = false;
        var quoteLine = 0;
        var fieldStarted = false;
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else
                {
                    if (c == '\n') line++;
                    field.Append(c);
                }
                continue;
            }
            if (c == '"' && field.Length == 0 && !fieldStarted) { quoted = true; quoteLine = line; fieldStarted = true; continue; }
            if (c == delimiter) { row.Add(field.ToString()); field.Clear(); fieldStarted = false; continue; }
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') continue;
            if (c == '\n' || c == '\r')
            {
                row.Add(field.ToString());
                rows.Add(row);
                row = new List<string>();
                field.Clear();
                fieldStarted = false;
                line++;
                continue;
            }
            field.Append(c);
            fieldStarted = true;
        }
        if (quoted) throw new CsvException($"A quoted field that starts on line {quoteLine} is never closed.");
        if (fieldStarted || field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }
}
