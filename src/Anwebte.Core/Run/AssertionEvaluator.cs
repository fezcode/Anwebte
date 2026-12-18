using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Query;
using Anwebte.Core.Scripting;

namespace Anwebte.Core.Run;

/// <summary>Evaluates assertion rows against a response. Schema rows need ajv and are run by the pipeline through scripts.</summary>
public static class AssertionEvaluator
{
    public const string SourceName = "assertion";

    public static string Name(Assertion a)
    {
        if (a.Source == AssertionSource.Schema) return "response matches schema";
        var label = a.Source switch
        {
            AssertionSource.Status => "status",
            AssertionSource.Header => "header " + a.Property,
            AssertionSource.Time => "response time",
            AssertionSource.Size => "response size",
            AssertionSource.Body => "body",
            _ => a.Property,
        };
        var op = a.Op switch
        {
            AssertionOp.Equals => "equals", AssertionOp.NotEquals => "does not equal", AssertionOp.Contains => "contains",
            AssertionOp.NotContains => "does not contain", AssertionOp.LessThan => "is less than", AssertionOp.GreaterThan => "is greater than",
            AssertionOp.Exists => "exists", AssertionOp.NotExists => "does not exist", AssertionOp.Matches => "matches", _ => "is",
        };
        return a.Op is AssertionOp.Exists or AssertionOp.NotExists ? $"{label} {op}" : $"{label} {op} {a.Expected}";
    }

    /// <summary>One value found for a source: its text, its JSON kind (for IsType), and the items of an array (for Contains).</summary>
    sealed record Found(string Text, string Kind, IReadOnlyList<string>? Items);

    public static TestResult Evaluate(Assertion a, ResponseResult response, string? bodyText = null)
    {
        var name = Name(a);
        TestResult Pass() => new(name, true, null, SourceName);
        TestResult Fail(string why) => new(name, false, why, SourceName);
        bodyText ??= response.Body is { IsBinary: false } b ? b.ReadText(50_000_000) : "";

        Found? found;
        try { found = Read(a, response, bodyText); }
        catch (Exception e) when (e is JsonException or XmlException or XPathException or ArgumentException or FormatException or InvalidOperationException)
        {
            return Fail($"could not read {a.Source} {a.Property}: {e.Message}".Replace("  ", " "));
        }

        switch (a.Op)
        {
            case AssertionOp.Exists: return found is not null ? Pass() : Fail($"{Subject(a)} was not found");
            case AssertionOp.NotExists: return found is null ? Pass() : Fail($"{Subject(a)} was found: {found.Text}");
        }
        if (found is null) return Fail($"{Subject(a)} was not found");
        var actual = found.Text;
        var expected = a.Expected;
        switch (a.Op)
        {
            case AssertionOp.Equals:
                return Same(actual, expected) ? Pass() : Fail($"expected {expected} but got {actual}");
            case AssertionOp.NotEquals:
                return !Same(actual, expected) ? Pass() : Fail($"expected anything but {expected}");
            case AssertionOp.Contains:
                return (found.Items?.Any(i => Same(i, expected)) ?? actual.Contains(expected, StringComparison.Ordinal)) ? Pass() : Fail($"{actual} does not contain {expected}");
            case AssertionOp.NotContains:
                return !(found.Items?.Any(i => Same(i, expected)) ?? actual.Contains(expected, StringComparison.Ordinal)) ? Pass() : Fail($"{Clip(actual)} contains {expected}");
            case AssertionOp.LessThan or AssertionOp.GreaterThan:
                if (!Number(actual, out var x)) return Fail($"{actual} is not a number");
                if (!Number(expected, out var y)) return Fail($"{expected} is not a number");
                return (a.Op == AssertionOp.LessThan ? x < y : x > y) ? Pass() : Fail($"{actual} is not {(a.Op == AssertionOp.LessThan ? "less" : "greater")} than {expected}");
            case AssertionOp.Matches:
                try { return Regex.IsMatch(actual, expected, RegexOptions.None, TimeSpan.FromSeconds(1)) ? Pass() : Fail($"{Clip(actual)} does not match {expected}"); }
                catch (ArgumentException e) { return Fail($"{expected} is not a valid regular expression: {e.Message}"); }
                catch (RegexMatchTimeoutException) { return Fail($"{expected} took too long to match"); }
            case AssertionOp.IsType:
                return string.Equals(found.Kind, expected.Trim(), StringComparison.OrdinalIgnoreCase) ? Pass() : Fail($"expected type {expected} but got {found.Kind}");
            default:
                return Fail("unknown check");
        }
    }

    static string Subject(Assertion a) => a.Source switch { AssertionSource.Header => "header " + a.Property, AssertionSource.Status => "status", _ => a.Property };

    static string Clip(string s) => s.Length > 200 ? s[..200] + "…" : s;

    static bool Number(string s, out double d) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);

    static bool Same(string actual, string expected) =>
        actual == expected || Number(actual, out var x) && Number(expected, out var y) && x == y;

    static Found? Read(Assertion a, ResponseResult r, string body)
    {
        static Found Text(string s) => new(s, "string", null);
        switch (a.Source)
        {
            case AssertionSource.Status:
                return r.Status is { } st ? new Found(st.ToString(CultureInfo.InvariantCulture), "number", null) : null;
            case AssertionSource.Header:
                var h = r.Headers.FirstOrDefault(x => x.Key.Equals(a.Property.Trim(), StringComparison.OrdinalIgnoreCase));
                return h.Key is null ? null : Text(h.Value);
            case AssertionSource.Time:
                return new Found(Math.Round(r.Timings.Total.TotalMilliseconds).ToString(CultureInfo.InvariantCulture), "number", null);
            case AssertionSource.Size:
                return new Found((r.Body?.Length ?? 0).ToString(CultureInfo.InvariantCulture), "number", null);
            case AssertionSource.Body:
                return Text(body);
            case AssertionSource.JsonPath:
                var root = JsonNode.Parse(body);
                var matches = JsonPath.Select(root, a.Property.Trim());
                if (matches.Count == 0) return null;
                if (matches.Count > 1) return new Found(JsonSerializer.Serialize(matches), "array", matches.Select(Scalar).ToList());
                return FromJson(matches[0]);
            case AssertionSource.XPath:
                var doc = XDocument.Parse(body);
                var value = doc.XPathEvaluate(a.Property.Trim());
                switch (value)
                {
                    case IEnumerable<object> nodes:
                        var list = nodes.Select(n => n switch { XElement e => e.Value, XAttribute at => at.Value, XText t => t.Value, _ => n.ToString() ?? "" }).ToList();
                        return list.Count == 0 ? null : list.Count == 1 ? Text(list[0]) : new Found(string.Join(", ", list), "array", list);
                    case double d: return new Found(d.ToString(CultureInfo.InvariantCulture), "number", null);
                    case bool bo: return new Found(bo ? "true" : "false", "boolean", null);
                    default: return Text(value?.ToString() ?? "");
                }
            default:
                return null;
        }
    }

    static string Scalar(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString() ?? "null";

    static Found FromJson(JsonNode? n) => n switch
    {
        null => new Found("null", "null", null),
        JsonArray arr => new Found(arr.ToJsonString(), "array", arr.Select(Scalar).ToList()),
        JsonObject o => new Found(o.ToJsonString(), "object", null),
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => new Found(v.GetValue<string>(), "string", null),
            JsonValueKind.Number => new Found(v.ToJsonString(), "number", null),
            JsonValueKind.True or JsonValueKind.False => new Found(v.ToJsonString(), "boolean", null),
            _ => new Found("null", "null", null),
        },
        _ => new Found(n.ToJsonString(), "string", null),
    };
}
