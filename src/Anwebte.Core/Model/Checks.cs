using Anwebte.Core.Variables;

namespace Anwebte.Core.Model;

public enum AssertionSource { Status, Header, JsonPath, XPath, Schema, Time, Size, Body }

public enum AssertionOp { Equals, NotEquals, Contains, NotContains, LessThan, GreaterThan, Exists, NotExists, Matches, IsType }

/// <summary>A check without code: Property is the header name, JSONPath or XPath (empty for the others); Expected holds the schema for Schema.</summary>
public sealed record Assertion(AssertionSource Source, string Property, AssertionOp Op, string Expected, bool Enabled = true);

public enum CaptureSource { JsonPath, Header, Regex, Status, XPath }

/// <summary>Takes a value from the response into a variable: a JSONPath, header name, regex (group 1, else the match) or XPath.</summary>
public sealed record Capture(CaptureSource Source, string Expression, string Variable, VariableScope Scope = VariableScope.Environment, bool Enabled = true);
