using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Xml.XPath;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Query;
using Anwebte.Core.Scripting;
using Anwebte.Core.Variables;
using Capture = Anwebte.Core.Model.Capture;

namespace Anwebte.Core.Run;

/// <summary>Runs capture rows: each found value goes into its variable; a miss leaves the variable as it was and warns.</summary>
public static class CaptureRunner
{
    public const string ScriptName = "Captures";

    public static (List<VariableChange> Changes, List<ConsoleEntry> Console) Run(IEnumerable<Capture> captures, ResponseResult response, VariableScopes scopes, string? bodyText = null)
    {
        var changes = new List<VariableChange>();
        var console = new List<ConsoleEntry>();
        bodyText ??= response.Body is { IsBinary: false } b ? b.ReadText(50_000_000) : "";
        var line = 0;
        foreach (var c in captures)
        {
            line++;
            if (!c.Enabled || c.Variable.Trim().Length == 0 || c.Scope is VariableScope.Data or VariableScope.Dynamic) continue;
            string? value;
            try { value = Read(c, response, bodyText); }
            catch (Exception e) when (e is System.Text.Json.JsonException or System.Xml.XmlException or XPathException or ArgumentException or RegexMatchTimeoutException)
            {
                console.Add(new ConsoleEntry(DateTimeOffset.Now, "warn", $"Capture of {c.Variable}: could not read {c.Expression}: {e.Message}", ScriptName));
                continue;
            }
            if (value is null)
            {
                console.Add(new ConsoleEntry(DateTimeOffset.Now, "warn", $"Capture of {c.Variable}: {Describe(c)} found nothing; the variable was left as it was.", ScriptName));
                continue;
            }
            scopes.Of(c.Scope)[c.Variable] = value;
            changes.Add(new VariableChange(c.Scope, c.Variable, value, ScriptName, line));
        }
        return (changes, console);
    }

    static string Describe(Capture c) => c.Source switch
    {
        CaptureSource.Header => "header " + c.Expression,
        CaptureSource.Status => "the status",
        _ => c.Expression,
    };

    static string? Read(Capture c, ResponseResult r, string body)
    {
        switch (c.Source)
        {
            case CaptureSource.Status:
                return r.Status?.ToString(CultureInfo.InvariantCulture);
            case CaptureSource.Header:
                var h = r.Headers.FirstOrDefault(x => x.Key.Equals(c.Expression.Trim(), StringComparison.OrdinalIgnoreCase));
                return h.Key is null ? null : h.Value;
            case CaptureSource.Regex:
                var m = Regex.Match(body, c.Expression, RegexOptions.None, TimeSpan.FromSeconds(1));
                return !m.Success ? null : m.Groups.Count > 1 ? m.Groups[1].Value : m.Value;
            case CaptureSource.JsonPath:
                var found = JsonPath.Select(JsonNode.Parse(body), c.Expression.Trim());
                if (found.Count == 0) return null;
                var n = found[0];
                return n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString() ?? "null";
            case CaptureSource.XPath:
                var value = XDocument.Parse(body).XPathEvaluate(c.Expression.Trim());
                return value switch
                {
                    IEnumerable<object> nodes => nodes.Select(x => x switch { XElement e => e.Value, XAttribute a => a.Value, _ => x.ToString() }).FirstOrDefault(),
                    double d => d.ToString(CultureInfo.InvariantCulture),
                    bool bo => bo ? "true" : "false",
                    _ => value?.ToString(),
                };
            default:
                return null;
        }
    }
}
