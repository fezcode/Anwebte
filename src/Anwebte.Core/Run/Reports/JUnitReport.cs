using System.Globalization;
using System.Xml.Linq;

namespace Anwebte.Core.Run;

/// <summary>JUnit XML for CI: one testsuite per request sent, one testcase per test; a failed request is an error.</summary>
public static class JUnitReport
{
    public static string Write(RunResult r)
    {
        var root = new XElement("testsuites");
        var id = 0;
        foreach (var s in r.Steps)
        {
            var name = r.Iterations > 1 ? $"{s.Name} (iteration {s.Iteration + 1})" : s.Name;
            var cases = new List<XElement>();
            var time = (s.Ms / 1000).ToString("0.###", CultureInfo.InvariantCulture);
            foreach (var t in s.Tests)
            {
                var c = new XElement("testcase", new XAttribute("name", Clean(t.Name)), new XAttribute("classname", Clean(s.Path)), new XAttribute("time", time));
                if (t.Skipped) c.Add(new XElement("skipped"));
                else if (!t.Passed) c.Add(new XElement("failure", new XAttribute("message", Clean(t.Error ?? "failed")), new XAttribute("type", "AssertionFailure"), Clean(t.Error ?? "")));
                cases.Add(c);
            }
            if (s.Error is not null && !s.Skipped)
                cases.Add(new XElement("testcase", new XAttribute("name", "request"), new XAttribute("classname", Clean(s.Path)), new XAttribute("time", time),
                    new XElement("error", new XAttribute("message", Clean(s.Error)), new XAttribute("type", "RequestError"), Clean(s.Error))));
            if (cases.Count == 0)
                cases.Add(new XElement("testcase", new XAttribute("name", $"{s.Method} responded {s.Status} {s.Reason}".Trim()), new XAttribute("classname", Clean(s.Path)), new XAttribute("time", time)));

            root.Add(new XElement("testsuite",
                new XAttribute("name", Clean(name)),
                new XAttribute("timestamp", r.Started.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
                new XAttribute("hostname", "localhost"),
                new XAttribute("tests", cases.Count),
                new XAttribute("failures", s.Tests.Count(t => !t.Passed && !t.Skipped)),
                new XAttribute("errors", s.Error is not null && !s.Skipped ? 1 : 0),
                new XAttribute("skipped", s.Tests.Count(t => t.Skipped)),
                new XAttribute("time", time),
                new XAttribute("package", Clean(r.Name)),
                new XAttribute("id", id++),
                new XElement("properties",
                    new XElement("property", new XAttribute("name", "method"), new XAttribute("value", s.Method)),
                    new XElement("property", new XAttribute("name", "url"), new XAttribute("value", Clean(s.Url)))),
                cases,
                new XElement("system-out", Clean(string.Join("\n", s.Console.Select(c => $"[{c.Level}] {c.Text}")))),
                new XElement("system-err", "")));
        }
        return new XDocument(new XDeclaration("1.0", "utf-8", null), root).Declaration + "\n" + root;
    }

    /// <summary>XML 1.0 cannot hold most control characters or unpaired surrogates: they become U+FFFD.</summary>
    static string Clean(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (char.IsHighSurrogate(ch) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(ch).Append(s[++i]); continue; }
            var ok = ch is '\t' or '\n' or '\r' || ch >= ' ' && !char.IsSurrogate(ch) && ch != '\uFFFE' && ch != '\uFFFF';
            sb.Append(ok ? ch : '\uFFFD');
        }
        return sb.ToString();
    }
}
