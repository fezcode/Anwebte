using System.Text;
using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Core.CodeGen;

public enum RenderedBodyKind { None, Text, UrlEncoded, Form, File }

public sealed record FormPart(string Name, string Value, bool IsFile);

/// <summary>
/// A request as code generators see it: variables resolved (or left as {{templates}} with empty scopes), auth applied,
/// ANWEBTE's own default headers left out.
/// </summary>
public sealed record RenderedRequest(
    string Method, string Url, IReadOnlyList<KeyValuePair<string, string>> Headers,
    RenderedBodyKind BodyKind, string BodyText, IReadOnlyList<KeyValuePair<string, string>> UrlEncoded,
    IReadOnlyList<FormPart> Form, string? FilePath)
{
    /// <summary>Only an HTTP token reaches a generator, so no language ever has to quote a method.</summary>
    public string Method { get; init; } = IsToken(Method) ? Method
        : throw new ArgumentException($"\"{Method}\" is not a valid HTTP method (letters, digits, - _ . only).", nameof(Method));

    public static bool IsToken(string method) =>
        method.Length > 0 && method.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.');

    public static RenderedRequest From(RequestSpec spec, AuthSpec auth, string authOwner, VariableScopes scopes, SecretVault vault, string workspaceRoot)
    {
        string R(string s) => VariableResolver.Resolve(s, scopes).Text;
        var method = spec.Method.Trim().ToUpperInvariant();
        var url = RequestPreparer.BuildUrl(spec, R);
        var headers = spec.Headers.Where(h => h.Enabled && h.Key.Trim().Length > 0)
            .Select(h => new KeyValuePair<string, string>(R(h.Key).Trim(), R(h.Value))).ToList();

        var kind = RenderedBodyKind.None;
        var text = "";
        var form = new List<FormPart>();
        var encoded = new List<KeyValuePair<string, string>>();
        string? file = null;
        string? contentType = null;
        switch (spec.Body.Mode)
        {
            case BodyMode.Raw:
                kind = RenderedBodyKind.Text;
                text = R(spec.Body.Raw);
                contentType = spec.Body.Language switch
                {
                    RawLanguage.Json => "application/json", RawLanguage.Xml => "application/xml", RawLanguage.Html => "text/html",
                    RawLanguage.JavaScript => "application/javascript", _ => "text/plain",
                };
                break;
            case BodyMode.GraphQL:
                kind = RenderedBodyKind.Text;
                var vars = R(spec.Body.GraphQLVariables).Trim();
                text = "{\"query\":" + System.Text.Json.JsonSerializer.Serialize(R(spec.Body.GraphQLQuery)) + (vars.Length > 0 ? ",\"variables\":" + vars : "") + "}";
                contentType = "application/json";
                break;
            case BodyMode.UrlEncoded:
                kind = RenderedBodyKind.UrlEncoded;
                encoded = spec.Body.UrlEncoded.Where(r => r.Enabled && r.Key.Length > 0).Select(r => new KeyValuePair<string, string>(R(r.Key), R(r.Value))).ToList();
                contentType = "application/x-www-form-urlencoded";
                break;
            case BodyMode.FormData:
                kind = RenderedBodyKind.Form;
                form = spec.Body.FormData.Where(r => r.Enabled && r.Key.Length > 0).Select(r => new FormPart(R(r.Key), R(r.Value), r.Kind == FormRowKind.File)).ToList();
                break;
            case BodyMode.Binary when spec.Body.BinaryFile is { Length: > 0 } f:
                kind = RenderedBodyKind.File;
                file = R(f);
                contentType = "application/octet-stream";
                break;
        }
        if (contentType is not null && !headers.Any(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            headers.Add(new("Content-Type", contentType));

        // Auth writes headers (and sometimes the query); signing schemes need the real URL and body, so it runs on a scratch message.
        try
        {
            var target = Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u : new Uri("http://placeholder.invalid/");
            using var scratch = new HttpRequestMessage(new HttpMethod(method.Length > 0 ? method : "GET"), target);
            try { scratch.Content = RequestPreparer.BuildBody(spec.Body, workspaceRoot, R); }
            catch (Exception e) when (e is RequestPreparationException or IOException) { }
            foreach (var h in headers) scratch.Headers.TryAddWithoutValidation(h.Key, h.Value);
            var before = scratch.RequestUri!.OriginalString;
            AuthResolver.Apply(scratch, new RequestContext(spec, auth, authOwner, scopes, vault, workspaceRoot), R);
            foreach (var h in scratch.Headers.Where(h => !headers.Any(x => x.Key.Equals(h.Key, StringComparison.OrdinalIgnoreCase))))
                headers.Add(new(h.Key, string.Join(", ", h.Value)));
            if (target == u && scratch.RequestUri!.OriginalString != before) url = scratch.RequestUri.OriginalString;
        }
        catch (Exception e) when (e is AuthException or ArgumentException or FormatException or InvalidOperationException) { }

        return new RenderedRequest(method, url, headers, kind, text, encoded, form, file);
    }

    /// <summary>The body as text, for languages that send a string (urlencoded rows joined and escaped).</summary>
    public string BodyAsText() => BodyKind switch
    {
        RenderedBodyKind.Text => BodyText,
        RenderedBodyKind.UrlEncoded => string.Join("&", UrlEncoded.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))),
        _ => "",
    };
}
