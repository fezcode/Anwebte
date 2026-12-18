using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Mock;

/// <summary>A call the mock received.</summary>
public sealed record MockRequest(string Method, string Path, IReadOnlyList<KeyValuePair<string, string>> Query,
    IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>A saved example a call may be answered with, and what its request looked like.</summary>
public sealed partial record MockCandidate(string Name, string Method, IReadOnlyList<string> Segments,
    IReadOnlyList<KeyValuePair<string, string>> Query, string? RequestBody, ExampleSpec Example)
{
    [GeneratedRegex(@"^\{\{[^}]+\}\}")]
    private static partial Regex LeadingVariable();

    /// <summary>A candidate from an example and the URL it answers (the example's own request when it kept one).</summary>
    public static MockCandidate From(string name, string method, string url, ExampleSpec example, string? requestBody = null)
    {
        var u = LeadingVariable().Replace(url.Trim(), "");
        if (Uri.TryCreate(u, UriKind.Absolute, out var abs) && abs.Scheme.StartsWith("http", StringComparison.Ordinal)) u = abs.PathAndQuery;
        var q = u.IndexOf('?');
        var path = q < 0 ? u : u[..q];
        var query = q < 0 ? [] : u[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Select(p => new KeyValuePair<string, string>(Uri.UnescapeDataString(p[0]), p.Length > 1 ? Uri.UnescapeDataString(p[1]) : "")).ToList();
        return new MockCandidate(name, method.ToUpperInvariant(), path.Split('/', StringSplitOptions.RemoveEmptyEntries), query, requestBody, example);
    }

    /// <summary>Every saved example of a collection's requests (reading them as they are now, so edits show at once).</summary>
    public static IReadOnlyList<MockCandidate> FromCollection(CollectionItem collection, WorkspaceStore store)
    {
        var list = new List<MockCandidate>();
        foreach (var r in collection.Descendants().OfType<RequestItem>().Where(r => r.Spec.Kind is RequestKinds.Http or RequestKinds.Soap))
            foreach (var e in store.Examples(r))
            {
                var req = e.Request ?? r.Spec;
                var body = req.Body.Mode == BodyMode.Raw && req.Body.Raw.Trim().Length > 0 ? req.Body.Raw : null;
                list.Add(From($"{r.Name} / {e.Name}", req.Method, req.Url, e, e.Request is null ? null : body));
            }
        return list;
    }
}

public sealed record MockMatch(MockCandidate Candidate, double Score);

/// <summary>
/// Postman's matching: the method must match; path segments match literally, or any value for a :var, {var} or
/// {{var}} segment (a literal match scores higher); query parameters in common raise the score, ones on only one
/// side lower it; an example whose saved request body equals the call's (JSON compared by value) scores higher, a different one lower.
/// x-mock-response-name / x-mock-response-code choose among the candidates first. Ties go to a 2xx, then the first.
/// </summary>
public static class MockMatcher
{
    public static MockMatch? Match(MockRequest call, IReadOnlyList<MockCandidate> candidates)
    {
        IEnumerable<MockCandidate> pool = candidates;
        if (call.Headers.TryGetValue("x-mock-response-name", out var wanted) && wanted.Length > 0)
            pool = pool.Where(c => c.Example.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) || c.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || c.Name.Split(" / ")[0].Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (call.Headers.TryGetValue("x-mock-response-code", out var code) && int.TryParse(code, out var status))
            pool = pool.Where(c => c.Example.Status == status);
        var segments = call.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        MockMatch? best = null;
        var index = 0;
        foreach (var c in pool)
        {
            index++;
            if (!c.Method.Equals(call.Method, StringComparison.OrdinalIgnoreCase) || c.Segments.Count != segments.Length) continue;
            double score = 0;
            var ok = true;
            for (var i = 0; i < segments.Length && ok; i++)
            {
                var s = c.Segments[i];
                if (IsVariable(s)) score += 1;
                else if (string.Equals(Uri.UnescapeDataString(s), Uri.UnescapeDataString(segments[i]), StringComparison.Ordinal)) score += 10;
                else ok = false;
            }
            if (!ok) continue;
            foreach (var (k, v) in c.Query)
                score += call.Query.Any(q => q.Key == k && (q.Value == v || IsVariable(v))) ? 5 : -2;
            foreach (var (k, _) in call.Query)
                if (!c.Query.Any(q => q.Key == k)) score -= 2;
            // A saved body that matches the call helps; one that does not counts against the example.
            if (c.RequestBody is { } body) score += SameBody(body, call.Body) ? 3 : -3;
            if (c.Example.Status is >= 200 and < 300) score += 0.5;
            score -= index * 1e-6;    // the first saved wins a tie
            if (best is null || score > best.Score) best = new MockMatch(c, score);
        }
        return best;
    }

    static bool IsVariable(string segment) =>
        segment.StartsWith(':') || segment.StartsWith('{') && segment.EndsWith('}');

    static bool SameBody(string a, string b)
    {
        if (a.Trim() == b.Trim()) return true;
        try { return JsonNode.DeepEquals(JsonNode.Parse(a), JsonNode.Parse(b)); }
        catch (JsonException) { return false; }
    }
}
