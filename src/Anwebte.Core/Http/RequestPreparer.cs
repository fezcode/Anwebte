using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;
using Anwebte.Core.Variables;

namespace Anwebte.Core.Http;

/// <summary>A request that cannot be built: bad URL, missing file and so on.</summary>
public sealed class RequestPreparationException(string message) : Exception(message);

/// <summary>Turns a <see cref="RequestSpec"/> into an <see cref="HttpRequestMessage"/>: variables, path variables, query, headers, body, auth.</summary>
public static partial class RequestPreparer
{
    /// <summary>Sent as User-Agent unless the request sets one. The app sets the real version at startup.</summary>
    public static string UserAgent { get; set; } = "ANWEBTE/0.1";

    static readonly HashSet<string> ContentHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Content-Length", "Content-Encoding", "Content-Disposition", "Content-Language",
        "Content-Location", "Content-MD5", "Content-Range", "Expires", "Last-Modified", "Allow",
    };

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.\-]*://")]
    private static partial Regex HasScheme();

    [GeneratedRegex(@"(?<=/):([A-Za-z0-9_\-.]+)")]
    private static partial Regex PathVariable();

    public static PreparedRequest Prepare(RequestContext ctx)
    {
        var spec = ctx.Spec;
        var unresolved = new List<VariableUse>();
        string R(string s)
        {
            var r = VariableResolver.Resolve(s, ctx.Scopes);
            unresolved.AddRange(r.Uses.Where(u => u.Value is null));
            return r.Text;
        }

        var url = BuildUrl(spec, R);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new RequestPreparationException($"Not a valid http(s) URL: {url}");

        var methodName = spec.Method.Trim().ToUpperInvariant();
        if (methodName.Length == 0 || !methodName.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.'))
            throw new RequestPreparationException($"\"{spec.Method}\" is not a valid HTTP method");
        var message = new HttpRequestMessage(new HttpMethod(methodName), uri);
        var contentHeaders = new List<(string Name, string Value)>();
        foreach (var h in spec.Headers.Where(h => h.Enabled))
        {
            var name = R(h.Key).Trim();
            if (name.Length == 0) continue;
            var value = R(h.Value);
            if (ContentHeaderNames.Contains(name)) contentHeaders.Add((name, value));
            else message.Headers.TryAddWithoutValidation(name, value);
        }

        message.Content = BuildBody(spec.Body, ctx.WorkspaceRoot, R);
        if (spec.Kind == RequestKinds.Soap)
        {
            // SOAP 1.1: text/xml and a SOAPAction header; SOAP 1.2: the action rides in the content type. A header the user set wins.
            var action = R(spec.Soap.Action);
            message.Content ??= new ByteArrayContent([]);
            if (!contentHeaders.Any(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            {
                message.Content.Headers.Remove("Content-Type");
                message.Content.Headers.TryAddWithoutValidation("Content-Type", Soap.Envelope.ContentType(spec.Soap.Version, action));
            }
            if (spec.Soap.Version == Soap.SoapVersion.Soap11 && !message.Headers.Contains("SOAPAction"))
                message.Headers.TryAddWithoutValidation("SOAPAction", "\"" + action + "\"");
        }
        if (contentHeaders.Count > 0)
        {
            message.Content ??= new ByteArrayContent([]);
            foreach (var (name, value) in contentHeaders)
            {
                message.Content.Headers.Remove(name);
                message.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        if (!message.Headers.Contains("User-Agent")) message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (!message.Headers.Contains("Accept")) message.Headers.TryAddWithoutValidation("Accept", "*/*");
        if (!message.Headers.Contains("Accept-Encoding")) message.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate, br");

        var beforeAuth = message.RequestUri!.OriginalString;
        var (applier, authFields) = Auth.AuthResolver.Apply(message, ctx, R);

        var sensitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Authorization", "Proxy-Authorization", "Cookie" };
        if (ctx.EffectiveAuth.Type == "apikey" && ctx.EffectiveAuth.Fields.TryGetValue("key", out var keyHeader)
            && (!ctx.EffectiveAuth.Fields.TryGetValue("in", out var where) || where != "query")) sensitive.Add(R(keyHeader).Trim());
        return new PreparedRequest
        {
            Message = message,
            // What history and the response pane show: the URL as written, before auth added anything to its query.
            ResolvedUrl = beforeAuth,
            Unresolved = unresolved.DistinctBy(u => u.Name).ToList(),
            SensitiveHeaders = sensitive,
            AuthApplier = applier,
            AuthFields = authFields,
            AuthContext = new Auth.AuthContext(ctx.Vault, ctx.AuthOwnerPath, R),
        };
    }

    /// <summary>
    /// The params table is the source of the query when it has rows (the editor keeps the URL in step);
    /// otherwise the URL's own query is sent as written.
    /// </summary>
    public static string BuildUrl(RequestSpec spec, Func<string, string> R)
    {
        var url = R(spec.Url).Trim();
        if (!HasScheme().IsMatch(url) && !url.StartsWith("{{", StringComparison.Ordinal)) url = "http://" + url;
        var hash = url.IndexOf('#');
        if (hash >= 0) url = url[..hash];
        var q = url.IndexOf('?');
        var path = q >= 0 ? url[..q] : url;
        var query = q >= 0 ? url[(q + 1)..] : "";

        var pathVars = spec.PathVariables.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        path = PathVariable().Replace(path, m => pathVars.TryGetValue(m.Groups[1].Value, out var v) ? Escape(R(v), PathAllowed) : m.Value);

        if (spec.Params.Count > 0)
            query = string.Join("&", spec.Params.Where(p => p.Enabled && p.Key.Length > 0)
                .Select(p => Escape(R(p.Key), QueryAllowed) + "=" + Escape(R(p.Value), QueryAllowed)));
        return query.Length > 0 ? path + "?" + query : path;
    }

    const string Unreserved = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~";
    const string QueryAllowed = Unreserved + "!$'()*,;:@/?";
    const string PathAllowed = Unreserved + "!$&'()*+,;=:@";
    const string FormAllowed = Unreserved + "!'()*";

    /// <summary>Percent-encodes characters outside <paramref name="allowed"/>, leaving existing %XX escapes alone.</summary>
    public static string Escape(string s, string allowed = QueryAllowed)
    {
        var sb = new StringBuilder(s.Length);
        var bytes = Encoding.UTF8.GetBytes(s);
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            if (b < 128 && allowed.Contains((char)b)) sb.Append((char)b);
            else if (b == '%' && i + 2 < bytes.Length && Uri.IsHexDigit((char)bytes[i + 1]) && Uri.IsHexDigit((char)bytes[i + 2])) sb.Append('%');
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    public static HttpContent? BuildBody(RequestBody body, string root, Func<string, string> R)
    {
        switch (body.Mode)
        {
            case BodyMode.Raw:
                return Bytes(Encoding.UTF8.GetBytes(R(body.Raw)), body.Language switch
                {
                    RawLanguage.Json => "application/json",
                    RawLanguage.Xml => "application/xml",
                    RawLanguage.Html => "text/html",
                    RawLanguage.JavaScript => "application/javascript",
                    _ => "text/plain",
                });
            case BodyMode.UrlEncoded:
                var form = string.Join("&", body.UrlEncoded.Where(r => r.Enabled && r.Key.Length > 0)
                    .Select(r => Escape(R(r.Key), FormAllowed) + "=" + Escape(R(r.Value), FormAllowed)));
                return Bytes(Encoding.UTF8.GetBytes(form), "application/x-www-form-urlencoded");
            case BodyMode.FormData:
                var multipart = new MultipartFormDataContent("----ANWEBTE" + Guid.NewGuid().ToString("N"));
                foreach (var row in body.FormData.Where(r => r.Enabled && r.Key.Length > 0))
                {
                    if (row.Kind == FormRowKind.File)
                    {
                        var path = ResolveFile(root, R(row.Value));
                        var part = new StreamContent(File.OpenRead(path));
                        part.Headers.ContentType = new MediaTypeHeaderValue(MimeTypes.For(path));
                        multipart.Add(part, R(row.Key), Path.GetFileName(path));
                    }
                    else
                    {
                        var part = new ByteArrayContent(Encoding.UTF8.GetBytes(R(row.Value)));
                        multipart.Add(part, R(row.Key));
                    }
                }
                return multipart;
            case BodyMode.Binary:
                if (string.IsNullOrEmpty(body.BinaryFile)) return null;
                var file = ResolveFile(root, R(body.BinaryFile));
                var content = new StreamContent(File.OpenRead(file));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                return content;
            case BodyMode.GraphQL:
                using (var ms = new MemoryStream())
                {
                    using (var w = new Utf8JsonWriter(ms))
                    {
                        w.WriteStartObject();
                        w.WriteString("query", R(body.GraphQLQuery));
                        if (body.GraphQLOperation.Trim().Length > 0) w.WriteString("operationName", body.GraphQLOperation.Trim());
                        var vars = R(body.GraphQLVariables).Trim();
                        if (vars.Length > 0)
                        {
                            try
                            {
                                using var doc = JsonDocument.Parse(vars);
                                w.WritePropertyName("variables");
                                doc.RootElement.WriteTo(w);
                            }
                            catch (JsonException e) { throw new RequestPreparationException("GraphQL variables are not valid JSON: " + e.Message); }
                        }
                        w.WriteEndObject();
                    }
                    return Bytes(ms.ToArray(), "application/json");
                }
            default:
                return null;
        }
    }

    static ByteArrayContent Bytes(byte[] bytes, string contentType)
    {
        var c = new ByteArrayContent(bytes);
        c.Headers.TryAddWithoutValidation("Content-Type", contentType);
        return c;
    }

    static string ResolveFile(string root, string path)
    {
        var full = Path.IsPathRooted(path) ? path : Path.Combine(root, path);
        if (!File.Exists(full)) throw new RequestPreparationException($"File not found: {path}");
        return full;
    }
}
