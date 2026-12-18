using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Interop;

/// <summary>
/// What counts as a credential in imported or exported requests, and how one is kept out of files: moved into the
/// request's auth (vaulted) or into a secret collection variable that the request then references.
/// </summary>
public static partial class Credentials
{
    [GeneratedRegex(@"(secret|passw|pwd|token|api[_-]?key|apikey|private|credential|session|cookie|bearer|signature|access[_-]?key|auth)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretNamePattern();

    [GeneratedRegex(@"^\s*\{\{[^{}]+\}\}\s*$")]
    private static partial Regex ReferencePattern();

    public static bool IsSecretName(string name) => SecretNamePattern().IsMatch(name);

    public static bool IsCredentialHeader(string name) =>
        name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) || name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase) || IsSecretName(name);

    /// <summary>A value that is only a {{variable}} reference: it holds no secret itself.</summary>
    public static bool IsReference(string value) => ReferencePattern().IsMatch(value);

    /// <summary>A copy with the values of secret-named properties replaced, at any depth.</summary>
    public static JsonNode? Redact(JsonNode? node, string replacement = "(secret)") => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key,
            IsSecretName(p.Key) && p.Value is JsonValue ? JsonValue.Create(replacement) : Redact(p.Value, replacement)))),
        JsonArray a => new JsonArray(a.Select(x => Redact(x, replacement)).ToArray()),
        _ => node?.DeepClone(),
    };

    /// <summary>JSON text with secret-named values replaced (text that is not JSON is returned as it is).</summary>
    public static string RedactJson(string text, string replacement = "(secret)")
    {
        try
        {
            var node = JsonNode.Parse(text);
            return node is null ? text : Redact(node, replacement)!.ToJsonString(new JsonSerializerOptions { WriteIndented = text.Contains('\n'), Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException) { return text; }
    }

    /// <summary>A form-encoded text (a=1&amp;b=2) with the values of secret-named keys replaced.</summary>
    public static string RedactForm(string text, string replacement = "(secret)") =>
        string.Join("&", text.Split('&').Select(pair =>
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) return pair;
            var key = Uri.UnescapeDataString(pair[..eq].Replace('+', ' '));
            return IsSecretName(key) ? pair[..(eq + 1)] + Uri.EscapeDataString(replacement) : pair;
        }));

    /// <summary>A URL with the values of secret-named query parameters replaced.</summary>
    public static string RedactUrl(string url, string replacement = "(secret)")
    {
        var q = url.IndexOf('?');
        if (q < 0) return url;
        var hash = url.IndexOf('#', q);
        var query = hash < 0 ? url[(q + 1)..] : url[(q + 1)..hash];
        return url[..(q + 1)] + RedactForm(query, replacement) + (hash < 0 ? "" : url[hash..]);
    }

    /// <summary>
    /// Moves every literal credential out of an imported request: Bearer and Basic Authorization become its auth;
    /// other credential headers, secret-named query parameters, form rows and JSON body values become secret collection
    /// variables (one per distinct value, in <paramref name="secrets"/>) that the request references. Save the
    /// collection afterwards to vault the new variables.
    /// </summary>
    public static void Sift(RequestSpec spec, CollectionItem collection, Dictionary<string, string> secrets, ImportReport report)
    {
        string Var(string name, string value) => "{{" + VariableFor(name, value, collection, secrets, report) + "}}";
        var kept = new List<KeyValueRow>();
        foreach (var h in spec.Headers)
        {
            if (h.Value.Length == 0 || h.Value.Contains("{{", StringComparison.Ordinal)) { kept.Add(h); continue; }
            if (h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && spec.Auth.Type is "inherit" or "noauth" or "")
            {
                var value = h.Value.Trim();
                if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    spec.Auth = new AuthSpec { Type = "bearer" };
                    spec.Auth.Fields["token"] = value[7..].Trim();
                    report.SecretsMoved++;
                    continue;
                }
                if (value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) && Decode(value[6..].Trim()) is { } pair)
                {
                    var colon = pair.IndexOf(':');
                    spec.Auth = new AuthSpec { Type = "basic" };
                    spec.Auth.Fields["username"] = colon < 0 ? pair : pair[..colon];
                    spec.Auth.Fields["password"] = colon < 0 ? "" : pair[(colon + 1)..];
                    report.SecretsMoved++;
                    continue;
                }
            }
            kept.Add(IsCredentialHeader(h.Key) ? h with { Value = Var(h.Key, h.Value) } : h);
        }
        spec.Headers = kept;

        var url = spec.Url;
        spec.Params = spec.Params.Select(p =>
        {
            if (!IsSecretName(p.Key) || p.Value.Length == 0 || p.Value.Contains("{{", StringComparison.Ordinal)) return p;
            var reference = Var(p.Key, p.Value);
            foreach (var raw in new[] { p.Value, Uri.EscapeDataString(p.Value) }.Distinct())
                url = url.Replace(p.Key + "=" + raw, p.Key + "=" + reference, StringComparison.Ordinal);
            return p with { Value = reference };
        }).ToList();
        spec.Url = url;

        spec.Body.UrlEncoded = spec.Body.UrlEncoded.Select(r =>
            IsSecretName(r.Key) && r.Value.Length > 0 && !r.Value.Contains("{{", StringComparison.Ordinal) ? r with { Value = Var(r.Key, r.Value) } : r).ToList();
        spec.Body.FormData = spec.Body.FormData.Select(r =>
            r.Kind == FormRowKind.Text && IsSecretName(r.Key) && r.Value.Length > 0 && !r.Value.Contains("{{", StringComparison.Ordinal) ? r with { Value = Var(r.Key, r.Value) } : r).ToList();
        if (spec.Body.Mode == BodyMode.Raw && spec.Body.Language == RawLanguage.Json && spec.Body.Raw.Length > 0)
        {
            try
            {
                if (JsonNode.Parse(spec.Body.Raw) is { } body)
                {
                    var changed = false;
                    void Walk(JsonNode? n)
                    {
                        if (n is JsonObject o)
                            foreach (var (k, v) in o.ToList())
                            {
                                if (IsSecretName(k) && v is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length > 0 && !s.Contains("{{", StringComparison.Ordinal))
                                {
                                    o[k] = Var(k, s);
                                    changed = true;
                                }
                                else Walk(v);
                            }
                        else if (n is JsonArray a) foreach (var x in a) Walk(x);
                    }
                    Walk(body);
                    if (changed) spec.Body.Raw = body.ToJsonString(new JsonSerializerOptions { WriteIndented = spec.Body.Raw.Contains('\n'), Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                }
            }
            catch (JsonException) { }
        }
    }

    public static string VariableFor(string name, string value, CollectionItem collection, Dictionary<string, string> secrets, ImportReport report)
    {
        if (secrets.TryGetValue(value, out var known)) return known;
        var baseName = Slug.From(name).Replace('-', '_');
        if (baseName.Length == 0) baseName = "secret";
        var variable = baseName;
        for (var i = 2; collection.Variables.Any(v => v.Key == variable); i++) variable = $"{baseName}_{i}";
        collection.Variables.Add(new VariableDef(variable, value, Secret: true));
        secrets[value] = variable;
        report.SecretsMoved++;
        return variable;
    }

    static string? Decode(string b64)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
        catch (FormatException) { return null; }
    }

    /// <summary>Runs an importer; a malformed file (any unexpected shape) becomes an <see cref="ImportException"/>, never a crash.</summary>
    public static T Guard<T>(Func<T> import)
    {
        try { return import(); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or KeyNotFoundException or JsonException
            or IndexOutOfRangeException or InvalidCastException or OverflowException or NullReferenceException)
        {
            throw new ImportException("The file has an unexpected shape: " + e.Message, e);
        }
    }
}
