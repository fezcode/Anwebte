namespace Anwebte.Core.GraphQL;

/// <summary>A type reference from introspection: NON_NULL and LIST wrap a named type.</summary>
public sealed record TypeRef(string Kind, string? Name, TypeRef? OfType)
{
    public string? Named => Name ?? OfType?.Named;
    public string Text => Kind switch
    {
        "NON_NULL" => (OfType?.Text ?? "?") + "!",
        "LIST" => "[" + (OfType?.Text ?? "?") + "]",
        _ => Name ?? "?",
    };
}

public sealed record GqlArg(string Name, TypeRef Type, string? Description, string? DefaultValue)
{
    public string TypeText => Type.Text;
}

public sealed record GqlField(string Name, TypeRef Type, IReadOnlyList<GqlArg> Args, string? Description, bool Deprecated)
{
    public string TypeText => Type.Text;
}

public sealed record GqlType(string Kind, string Name, string? Description, IReadOnlyList<GqlField> Fields, IReadOnlyList<GqlArg> InputFields, IReadOnlyList<string> EnumValues);

public sealed record GqlSchema(string? QueryType, string? MutationType, string? SubscriptionType, IReadOnlyDictionary<string, GqlType> Types)
{
    /// <summary>The user-facing types (not the introspection __ types), by name.</summary>
    public IEnumerable<GqlType> UserTypes => Types.Values.Where(t => !t.Name.StartsWith("__", StringComparison.Ordinal)).OrderBy(t => t.Name, StringComparer.Ordinal);
}
