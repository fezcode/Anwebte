using System.Text;

namespace Anwebte.Core.CodeGen;

public enum CurlShell { Bash, Cmd }

/// <summary>cURL commands in bash quoting or Windows cmd quoting (as browsers copy them); both parse back with CurlParser.</summary>
public static class CurlGenerator
{
    public static string Generate(RenderedRequest r, CurlShell shell = CurlShell.Bash)
    {
        // Flags and their values are kept apart: every value is quoted, whatever it starts with.
        var args = new List<(string Flag, string Value)>();
        if (r.Method != "GET" || r.BodyKind != RenderedBodyKind.None) args.Add(("-X", r.Method));
        foreach (var h in r.Headers) args.Add(("-H", $"{h.Key}: {h.Value}"));
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text: args.Add(("--data-raw", r.BodyText)); break;
            case RenderedBodyKind.UrlEncoded: args.Add(("--data-raw", r.BodyAsText())); break;
            case RenderedBodyKind.Form:
                // -F reads files for values starting with @ or <; text parts use --form-string, which never does.
                foreach (var p in r.Form) args.Add(p.IsFile ? ("-F", $"{p.Name}=@{p.Value}") : ("--form-string", $"{p.Name}={p.Value}"));
                break;
            case RenderedBodyKind.File: args.Add(("--data-binary", "@" + r.FilePath)); break;
        }
        var sb = new StringBuilder("curl ").Append(Quote(r.Url, shell));
        foreach (var (flag, value) in args)
            sb.Append(shell == CurlShell.Bash ? " \\\n  " : " ^\n  ").Append(flag).Append(' ').Append(Quote(value, shell));
        return sb.ToString();
    }

    static string Quote(string value, CurlShell shell)
    {
        if (shell == CurlShell.Bash) return "'" + value.Replace("'", "'\\''") + "'";
        // cmd: ^" ... ^" with every cmd metacharacter caret-escaped; inside, backslash and quote escaped for the program.
        var inner = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var sb = new StringBuilder("^\"");
        foreach (var c in inner)
        {
            if ("^&|<>%\"()!".Contains(c)) sb.Append('^');
            if (c == '\n') { sb.Append("^\n\n"); continue; }
            sb.Append(c);
        }
        return sb.Append("^\"").ToString();
    }
}
