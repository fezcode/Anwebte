using System.Text;
using System.Text.RegularExpressions;

namespace Anwebte.Core.Variables;

/// <summary>One <c>{{name}}</c> occurrence in a template. Value and Source are null when it is undefined.</summary>
public sealed record VariableUse(string Name, string? Value, VariableScope? Source, int Start, int Length);

public sealed record Resolved(string Text, IReadOnlyList<VariableUse> Uses)
{
    public bool HasUnresolved => Uses.Any(u => u.Value is null);
}

public static partial class VariableResolver
{
    const int MaxDepth = 10;

    [GeneratedRegex(@"\{\{([^{}]+?)\}\}")]
    private static partial Regex Placeholder();

    public static Resolved Resolve(string template, VariableScopes scopes)
    {
        if (template.IndexOf("{{", StringComparison.Ordinal) < 0) return new Resolved(template, []);
        var uses = new List<VariableUse>();
        var text = Expand(template, scopes, 0, uses);
        return new Resolved(text, uses);
    }

    public static IReadOnlyList<VariableUse> Scan(string template, VariableScopes scopes) => Resolve(template, scopes).Uses;

    static string Expand(string template, VariableScopes scopes, int depth, List<VariableUse>? uses)
    {
        var sb = new StringBuilder();
        var last = 0;
        foreach (Match m in Placeholder().Matches(template))
        {
            sb.Append(template, last, m.Index - last);
            last = m.Index + m.Length;
            var name = m.Groups[1].Value;
            string? value = null;
            VariableScope? source = null;
            if (scopes.TryGet(name, out var v, out var scope))
            {
                value = depth < MaxDepth && v.Contains("{{", StringComparison.Ordinal) ? Expand(v, scopes, depth + 1, null) : v;
                source = scope;
            }
            else if (name.StartsWith('$') && DynamicVariables.TryGet(name, out var dyn))
            {
                value = dyn;
                source = VariableScope.Dynamic;
            }
            uses?.Add(new VariableUse(name, value, source, m.Index, m.Length));
            sb.Append(value ?? m.Value);
        }
        sb.Append(template, last, template.Length - last);
        return sb.ToString();
    }
}
