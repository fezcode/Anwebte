using Anwebte.Core.Model;
using Anwebte.Core.Scripting;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Run;

/// <summary>A {{variable}} in the request as sent: its value then, its scope, and where it appeared ("url", "header Accept", …).</summary>
public sealed record TracedUse(string Name, string? Value, VariableScope? Source, string Where);

/// <summary>Everything known about one variable after a send.</summary>
public sealed record TraceView(string Name, string? FinalValue, VariableScope? Source, IReadOnlyList<VariableChange> Changes, IReadOnlyList<string> UsedIn);

public static class VariableTrace
{
    public const string Hidden = "••••";

    /// <summary>The trace of <paramref name="name"/>; values of <paramref name="secretNames"/> are masked.</summary>
    public static TraceView For(SendOutcome outcome, string name, IReadOnlySet<string> secretNames)
    {
        var secret = secretNames.Contains(name);
        string? Mask(string? v) => v is not null && secret ? Hidden : v;
        string? value = null;
        VariableScope? source = null;
        if (outcome.Scopes.TryGet(name, out var v, out var s)) { value = v; source = s; }
        else if (outcome.Uses.FirstOrDefault(u => u.Name == name) is { Source: VariableScope.Dynamic } dyn) { value = dyn.Value; source = VariableScope.Dynamic; }
        var changes = outcome.Changes.Where(c => c.Key == name).Select(c => c with { Value = Mask(c.Value) }).ToList();
        var used = outcome.Uses.Where(u => u.Name == name).Select(u => u.Where).Distinct().ToList();
        return new TraceView(name, Mask(value), source, changes, used);
    }

    /// <summary>Every variable reference in the request, in reading order: URL, params, path, headers, body, auth.</summary>
    public static List<TracedUse> Scan(RequestSpec spec, AuthSpec auth, VariableScopes scopes)
    {
        var uses = new List<TracedUse>();
        void Add(string? template, string where)
        {
            if (string.IsNullOrEmpty(template) || !template.Contains("{{", StringComparison.Ordinal)) return;
            foreach (var u in VariableResolver.Scan(template, scopes)) uses.Add(new TracedUse(u.Name, u.Value, u.Source, where));
        }
        Add(spec.Url, "url");
        foreach (var p in spec.Params.Where(p => p.Enabled)) { Add(p.Key, "param " + p.Key); Add(p.Value, "param " + p.Key); }
        foreach (var p in spec.PathVariables.Where(p => p.Enabled)) Add(p.Value, "path :" + p.Key);
        foreach (var h in spec.Headers.Where(h => h.Enabled)) { Add(h.Key, "header " + h.Key); Add(h.Value, "header " + h.Key); }
        switch (spec.Body.Mode)
        {
            case BodyMode.Raw: Add(spec.Body.Raw, "body"); break;
            case BodyMode.UrlEncoded: foreach (var r in spec.Body.UrlEncoded.Where(r => r.Enabled)) { Add(r.Key, "body field " + r.Key); Add(r.Value, "body field " + r.Key); } break;
            case BodyMode.FormData: foreach (var r in spec.Body.FormData.Where(r => r.Enabled)) { Add(r.Key, "body field " + r.Key); Add(r.Value, "body field " + r.Key); } break;
            case BodyMode.GraphQL: Add(spec.Body.GraphQLQuery, "body"); Add(spec.Body.GraphQLVariables, "body"); break;
        }
        foreach (var (field, value) in auth.Fields) Add(value, "auth " + field);
        return uses;
    }
}
