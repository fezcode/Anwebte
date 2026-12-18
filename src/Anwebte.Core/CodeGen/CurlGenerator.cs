using System.Text;

namespace Anwebte.Core.CodeGen;

public enum CurlShell { Bash, Cmd }

/// <summary>cURL commands in bash quoting or Windows cmd quoting (as browsers copy them); both parse back with CurlParser.</summary>
public static class CurlGenerator
{
    public static string Generate(RenderedRequest r, CurlShell shell = CurlShell.Bash)
    {
        var args = new List<string>();
        if (r.Method != "GET" || r.BodyKind != RenderedBodyKind.None) { args.Add("-X"); args.Add(r.Method); }
        foreach (var h in r.Headers) { args.Add("-H"); args.Add($"{h.Key}: {h.Value}"); }
        switch (r.BodyKind)
        {
            case RenderedBodyKind.Text: args.Add("--data-raw"); args.Add(r.BodyText); break;
            case RenderedBodyKind.UrlEncoded: args.Add("--data-raw"); args.Add(r.BodyAsText()); break;
            case RenderedBodyKind.Form:
                foreach (var p in r.Form) { args.Add("-F"); args.Add(p.IsFile ? $"{p.Name}=@{p.Value}" : $"{p.Name}={p.Value}"); }
                break;
            case RenderedBodyKind.File: args.Add("--data-binary"); args.Add("@" + r.FilePath); break;
        }
        var sb = new StringBuilder("curl ").Append(Quote(r.Url, shell));
        for (var i = 0; i < args.Count; i++)
        {
            var isFlag = args[i].StartsWith('-');
            if (isFlag) sb.Append(shell == CurlShell.Bash ? " \\\n  " : " ^\n  ").Append(args[i]);
            else sb.Append(' ').Append(Quote(args[i], shell));
        }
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
