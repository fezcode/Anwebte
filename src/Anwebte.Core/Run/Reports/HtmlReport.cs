using System.Globalization;
using System.Net;
using System.Text;

namespace Anwebte.Core.Run;

/// <summary>A single, self-contained HTML page (no scripts, no external assets) summarizing a run.</summary>
public static class HtmlReport
{
    static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static string Write(RunResult r)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\">");
        sb.Append($"<title>{E(r.Name)} · ANWEBTE run</title><style>");
        sb.Append("""
            body{margin:0;background:#1d211b;color:#e4e6dc;font:14px/1.45 "Segoe UI",system-ui,sans-serif}
            header{padding:22px 28px;background:#23271f;border-bottom:1px solid #383d33}
            h1{margin:0 0 4px;font:600 20px "Bahnschrift","Segoe UI",sans-serif}
            .muted{color:#9ea396}.mono{font-family:"Cascadia Mono",Consolas,monospace;font-size:12.5px}
            .totals{display:flex;gap:28px;margin-top:14px}.totals b{display:block;font:600 22px "Bahnschrift",sans-serif}
            .ok{color:#8fc27a}.bad{color:#e0745f}.warn{color:#e3b55a}
            main{padding:10px 28px 40px}table{border-collapse:collapse;width:100%}
            td,th{text-align:left;padding:7px 10px;border-bottom:1px solid #33382e;vertical-align:top}th{color:#9ea396;font-weight:500;font-size:12px}
            .tag{display:inline-block;padding:0 6px;border-radius:3px;font-size:11px;font-weight:600}
            .pass{background:#2f4226;color:#a6d68f}.fail{background:#4a2a23;color:#f0927e}.skip{background:#33382e;color:#9ea396}
            details{margin:4px 0}summary{cursor:pointer;color:#9ea396}pre{white-space:pre-wrap;margin:4px 0}
            """);
        sb.Append("</style></head><body><header>");
        sb.Append($"<h1>{E(r.Name)}</h1><div class=\"muted\">{E(r.Started.LocalDateTime.ToString("MMMM d, yyyy HH:mm:ss", CultureInfo.InvariantCulture))}");
        if (r.Environment is not null) sb.Append($" · environment {E(r.Environment)}");
        sb.Append($" · {r.Iterations} iteration{(r.Iterations == 1 ? "" : "s")} · {r.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s</div>");
        if (r.Cancelled) sb.Append("<div class=\"warn\">The run was cancelled.</div>");
        if (r.StoppedReason is not null) sb.Append($"<div class=\"warn\">{E(r.StoppedReason)}</div>");
        sb.Append("<div class=\"totals\">");
        sb.Append($"<div><b class=\"{(r.TestsFailed == 0 ? "ok" : "bad")}\">{r.TestsPassed}/{r.TestsTotal}</b><span class=\"muted\">{r.TestsPassed} of {r.TestsTotal} tests passed</span></div>");
        sb.Append($"<div><b>{r.Steps.Count}</b><span class=\"muted\">requests</span></div>");
        sb.Append($"<div><b class=\"{(r.RequestsFailed == 0 ? "ok" : "bad")}\">{r.RequestsFailed}</b><span class=\"muted\">requests failed</span></div>");
        var avg = r.Steps.Count == 0 ? 0 : r.Steps.Average(s => s.Ms);
        sb.Append($"<div><b>{avg.ToString("0", CultureInfo.InvariantCulture)} ms</b><span class=\"muted\">average response</span></div>");
        sb.Append("</div></header><main><table><thead><tr><th>#</th><th>Request</th><th>Status</th><th>Time</th><th>Tests</th></tr></thead><tbody>");
        var n = 0;
        foreach (var s in r.Steps)
        {
            n++;
            var status = s.Skipped ? "<span class=\"muted\">skipped</span>" : s.Error is not null ? $"<span class=\"bad\">{E(s.Error)}</span>"
                : $"<span class=\"{(s.Status < 400 ? "ok" : "bad")}\">{s.Status} {E(s.Reason)}</span>";
            sb.Append($"<tr><td class=\"muted\">{n}{(r.Iterations > 1 ? $"<br>it. {s.Iteration + 1}" : "")}</td>");
            sb.Append($"<td><b>{E(s.Name)}</b><br><span class=\"mono muted\">{E(s.Method)} {E(s.Url)}</span>");
            if (s.Console.Count > 0)
            {
                sb.Append($"<details><summary>Console ({s.Console.Count})</summary><pre class=\"mono\">");
                foreach (var c in s.Console) sb.Append(E($"[{c.Level}] {c.Text}")).Append('\n');
                sb.Append("</pre></details>");
            }
            sb.Append($"</td><td>{status}</td><td class=\"mono\">{s.Ms.ToString("0", CultureInfo.InvariantCulture)} ms</td><td>");
            foreach (var t in s.Tests)
            {
                var (cls, word) = t.Skipped ? ("skip", "SKIP") : t.Passed ? ("pass", "PASS") : ("fail", "FAIL");
                sb.Append($"<div><span class=\"tag {cls}\">{word}</span> {E(t.Name)}");
                if (!t.Passed && !t.Skipped && t.Error is not null) sb.Append($"<div class=\"mono bad\">{E(t.Error)}</div>");
                sb.Append("</div>");
            }
            sb.Append("</td></tr>");
        }
        sb.Append("</tbody></table><p class=\"muted\">Made by ANWEBTE.</p></main></body></html>\n");
        return sb.ToString();
    }
}
