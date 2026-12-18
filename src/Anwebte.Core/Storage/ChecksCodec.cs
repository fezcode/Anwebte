using Anwebte.Core.Model;
using Anwebte.Core.Variables;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.Storage;

/// <summary>(assertions) and (captures) lists in request files.</summary>
internal static class ChecksCodec
{
    static readonly Dictionary<AssertionSource, string> Sources = new()
    {
        [AssertionSource.Status] = "status", [AssertionSource.Header] = "header", [AssertionSource.JsonPath] = "jsonpath",
        [AssertionSource.XPath] = "xpath", [AssertionSource.Schema] = "schema", [AssertionSource.Time] = "time",
        [AssertionSource.Size] = "size", [AssertionSource.Body] = "body",
    };

    static readonly Dictionary<AssertionOp, string> Ops = new()
    {
        [AssertionOp.Equals] = "equals", [AssertionOp.NotEquals] = "not-equals", [AssertionOp.Contains] = "contains",
        [AssertionOp.NotContains] = "not-contains", [AssertionOp.LessThan] = "less-than", [AssertionOp.GreaterThan] = "greater-than",
        [AssertionOp.Exists] = "exists", [AssertionOp.NotExists] = "not-exists", [AssertionOp.Matches] = "matches", [AssertionOp.IsType] = "is-type",
    };

    static readonly Dictionary<CaptureSource, string> CaptureSources = new()
    {
        [CaptureSource.JsonPath] = "jsonpath", [CaptureSource.Header] = "header", [CaptureSource.Regex] = "regex",
        [CaptureSource.Status] = "status", [CaptureSource.XPath] = "xpath",
    };

    static T Parse<T>(Dictionary<T, string> map, string? text, T fallback) where T : notnull =>
        map.FirstOrDefault(p => p.Value == text) is { Value: not null } hit ? hit.Key : fallback;

    public static PimlArray WriteAssertions(IEnumerable<Assertion> list)
    {
        var a = new PimlArray();
        foreach (var x in list)
        {
            var o = new PimlObject { { "source", new PimlString(Sources[x.Source]) } };
            if (x.Property.Length > 0) o.Add("property", new PimlString(x.Property));
            o.Add("op", new PimlString(Ops[x.Op]));
            if (x.Expected.Length > 0) PutExact(o, "expected", x.Expected);
            if (!x.Enabled) o.Add("disabled", true);
            a.Add(o);
        }
        return a;
    }

    public static List<Assertion> ReadAssertions(PimlObject root) => Items(root, "assertions").Select(o => new Assertion(
        Parse(Sources, Str(o, "source"), AssertionSource.Status), Str(o, "property") ?? "", Parse(Ops, Str(o, "op"), AssertionOp.Equals),
        Exact(o, "expected") ?? "", !Bool(o, "disabled", false))).ToList();

    public static PimlArray WriteCaptures(IEnumerable<Capture> list)
    {
        var a = new PimlArray();
        foreach (var x in list)
        {
            var o = new PimlObject { { "source", new PimlString(CaptureSources[x.Source]) } };
            if (x.Expression.Length > 0) PutExact(o, "expression", x.Expression);
            o.Add("variable", new PimlString(x.Variable));
            o.Add("scope", new PimlString(x.Scope.ToString().ToLowerInvariant()));
            if (!x.Enabled) o.Add("disabled", true);
            a.Add(o);
        }
        return a;
    }

    public static List<Capture> ReadCaptures(PimlObject root) => Items(root, "captures").Select(o => new Capture(
        Parse(CaptureSources, Str(o, "source"), CaptureSource.JsonPath), Exact(o, "expression") ?? "", Str(o, "variable") ?? "",
        Enum.TryParse<VariableScope>(Str(o, "scope"), true, out var s) && s is not VariableScope.Data and not VariableScope.Dynamic ? s : VariableScope.Environment,
        !Bool(o, "disabled", false))).ToList();
}
