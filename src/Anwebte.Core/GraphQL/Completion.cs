using System.Text;

namespace Anwebte.Core.GraphQL;

public sealed record CompletionItem(string Label, string Detail, string Kind);

/// <summary>
/// Suggestions at a cursor in a GraphQL document: fields of the type being selected, arguments of the field being
/// called, enum values for an argument, or type names after "... on". A tolerant scan, not a full parser: it works on
/// the half-typed queries people complete.
/// </summary>
public static class Completion
{
    enum Tk { Name, Punct }
    readonly record struct Token(Tk Kind, string Text);

    sealed class Frame(GqlType? type)
    {
        public GqlType? Type { get; } = type;
        public GqlField? LastField { get; set; }
    }

    public static IReadOnlyList<CompletionItem> At(GqlSchema schema, string text, int cursor)
    {
        cursor = Math.Clamp(cursor, 0, text.Length);
        var before = text[..cursor];
        var prefixStart = cursor;
        while (prefixStart > 0 && (char.IsLetterOrDigit(before[prefixStart - 1]) || before[prefixStart - 1] == '_')) prefixStart--;
        var prefix = before[prefixStart..];
        var tokens = Tokenize(before[..prefixStart]);

        var stack = new Stack<Frame>();
        string? opType = null;
        string? fragmentType = null;
        string? inlineType = null;
        GqlField? argsField = null;
        var parenDepth = 0;
        var usedArgs = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var prev = i > 0 ? tokens[i - 1] : default;
            var next = i + 1 < tokens.Count ? tokens[i + 1] : default;
            if (t.Kind == Tk.Punct)
            {
                switch (t.Text)
                {
                    case "{":
                        if (stack.Count == 0)
                        {
                            var root = fragmentType ?? (opType switch { "mutation" => schema.MutationType, "subscription" => schema.SubscriptionType, _ => schema.QueryType });
                            stack.Push(new Frame(Find(schema, root)));
                        }
                        else if (inlineType is not null) stack.Push(new Frame(Find(schema, inlineType)));
                        else stack.Push(new Frame(Find(schema, stack.Peek().LastField?.Type.Named)));
                        inlineType = null;
                        break;
                    case "}":
                        if (stack.Count > 0) stack.Pop();
                        if (stack.Count == 0) { opType = null; fragmentType = null; }
                        break;
                    case "(":
                        parenDepth++;
                        if (parenDepth == 1) { argsField = stack.Count > 0 ? stack.Peek().LastField : null; usedArgs.Clear(); }
                        break;
                    case ")":
                        parenDepth = Math.Max(0, parenDepth - 1);
                        if (parenDepth == 0) argsField = null;
                        break;
                }
                continue;
            }
            if (stack.Count == 0)
            {
                if (t.Text is "query" or "mutation" or "subscription" && opType is null && fragmentType is null) opType = t.Text;
                else if (prev.Text == "on" && fragmentType is null && tokens.Take(i).Any(x => x.Text == "fragment")) fragmentType = t.Text;
                continue;
            }
            if (parenDepth > 0)
            {
                if (next.Text == ":" && parenDepth == 1) usedArgs.Add(t.Text);
                continue;
            }
            if (prev.Text == "..." && t.Text == "on") continue;
            if (prev.Text == "on" && i >= 2 && tokens[i - 2].Text == "...") { inlineType = t.Text; continue; }
            if (next.Text == ":") continue; // alias
            if (stack.Peek().Type?.Fields.FirstOrDefault(f => f.Name == t.Text) is { } field) stack.Peek().LastField = field;
        }

        IEnumerable<CompletionItem> items = [];
        var last = tokens.Count > 0 ? tokens[^1] : default;
        var beforeLast = tokens.Count > 1 ? tokens[^2] : default;
        if (last.Text == "on" && beforeLast.Text == "...")
            items = schema.UserTypes.Where(x => x.Kind is "OBJECT" or "INTERFACE" or "UNION").Select(x => new CompletionItem(x.Name, x.Kind.ToLowerInvariant(), "type"));
        else if (parenDepth > 0 && argsField is not null)
        {
            if (last.Text == ":" && argsField.Args.FirstOrDefault(a => a.Name == beforeLast.Text) is { } arg)
                items = Find(schema, arg.Type.Named) is { Kind: "ENUM" } e ? e.EnumValues.Select(v => new CompletionItem(v, arg.Type.Named!, "value")) : [];
            else if (last.Text is "(" or "," || last.Kind == Tk.Name || last.Text is "]" or "}")
                items = argsField.Args.Where(a => !usedArgs.Contains(a.Name)).Select(a => new CompletionItem(a.Name, a.TypeText, "argument"));
        }
        else if (stack.Count > 0 && parenDepth == 0)
            items = (stack.Peek().Type?.Fields ?? []).Select(f => new CompletionItem(f.Name, f.TypeText + (f.Args.Count > 0 ? $" ({f.Args.Count} args)" : ""), "field"));
        else if (stack.Count == 0)
            items = new[] { "query", "mutation", "subscription", "fragment" }.Select(k => new CompletionItem(k, "keyword", "keyword"));

        return items.Where(i => i.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    static GqlType? Find(GqlSchema schema, string? name) => name is not null && schema.Types.TryGetValue(name, out var t) ? t : null;

    static List<Token> Tokenize(string s)
    {
        var list = new List<Token>();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c) || c == ',') { if (c == ',') list.Add(new Token(Tk.Punct, ",")); continue; }
            if (c == '#') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '"')
            {
                if (i + 2 < s.Length && s[i + 1] == '"' && s[i + 2] == '"')
                {
                    var end = s.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                    i = end < 0 ? s.Length : end + 2;
                }
                else
                {
                    i++;
                    while (i < s.Length && s[i] != '"') { if (s[i] == '\\') i++; i++; }
                }
                list.Add(new Token(Tk.Name, "\"string\""));
                continue;
            }
            if (c == '.' && i + 2 < s.Length && s[i + 1] == '.' && s[i + 2] == '.') { list.Add(new Token(Tk.Punct, "...")); i += 2; continue; }
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
            {
                var sb = new StringBuilder();
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '-' or '.')) sb.Append(s[i++]);
                i--;
                list.Add(new Token(Tk.Name, sb.ToString()));
                continue;
            }
            list.Add(new Token(Tk.Punct, c.ToString()));
        }
        return list;
    }
}
