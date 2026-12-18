using System.Text;
using System.Text.RegularExpressions;
using Anwebte.Core.Model;

namespace Anwebte.Core.Paste;

/// <summary>
/// A parsed cURL command plus what was done with its credentials: Authorization moved into auth (vaulted on save),
/// cookies handed to the cookie jar, other credential headers dropped. None of them stay as header rows.
/// </summary>
public sealed record CurlParseResult(RequestSpec Spec, int MovedCredentials, IReadOnlyList<string> Cookies, IReadOnlyList<string> DroppedHeaders);

/// <summary>Turns a pasted cURL command (bash or Windows cmd quoting, as browsers copy them) into a request.</summary>
public static partial class CurlParser
{
    [GeneratedRegex(@"^\s*curl(\.exe)?\s", RegexOptions.IgnoreCase)]
    private static partial Regex CurlStart();

    static readonly HashSet<string> IgnoredWithValue =
    [
        "-o", "--output", "-m", "--max-time", "--connect-timeout", "-w", "--write-out", "--retry", "-x", "--proxy",
        "-c", "--cookie-jar", "--cacert", "--cert", "-E", "--key", "--resolve", "--limit-rate", "-r", "--range",
        "--retry-delay", "--retry-max-time", "-T", "--upload-file", "--interface", "--dns-servers",
    ];

    public static bool LooksLikeCurl(string text) => CurlStart().IsMatch(text + " ");

    static readonly HashSet<string> CredentialHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "x-api-key", "api-key", "apikey", "x-auth-token", "x-access-token", "proxy-authorization", "x-csrf-token", "x-xsrf-token",
    };

    public static RequestSpec? Parse(string text) => ParseWithReport(text)?.Spec;

    public static CurlParseResult? ParseWithReport(string text) => ParseRaw(text) is { } spec ? Sift(spec) : null;

    /// <summary>Moves credentials out of headers (into Auth, whose secrets go to the vault) and cookies into the jar.</summary>
    internal static CurlParseResult Sift(RequestSpec spec)
    {
        var moved = 0;
        var cookies = new List<string>();
        var dropped = new List<string>();
        var kept = new List<KeyValueRow>();
        var authFromFlag = spec.Auth.Type != "inherit";
        foreach (var h in spec.Headers)
        {
            if (h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && !authFromFlag && spec.Auth.Type == "inherit" && ToAuth(h.Value) is { } auth)
            {
                spec.Auth = auth;
                moved++;
            }
            else if (h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                dropped.Add(h.Key);
            }
            else if (h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
            {
                cookies.AddRange(h.Value.Split(';').Select(c => c.Trim()).Where(c => c.Contains('=')));
            }
            else if (CredentialHeaders.Contains(h.Key))
            {
                if (spec.Auth.Type == "inherit" && h.Key.Contains("key", StringComparison.OrdinalIgnoreCase))
                {
                    spec.Auth = new AuthSpec { Type = "apikey" };
                    spec.Auth.Fields["key"] = h.Key;
                    spec.Auth.Fields["value"] = h.Value;
                    moved++;
                }
                else dropped.Add(h.Key);
            }
            else kept.Add(h);
        }
        spec.Headers = kept;
        return new CurlParseResult(spec, moved, cookies, dropped);
    }

    static AuthSpec? ToAuth(string value)
    {
        var v = value.Trim();
        if (v.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var a = new AuthSpec { Type = "bearer" };
            a.Fields["token"] = v[7..].Trim();
            return a;
        }
        if (v.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(v[6..].Trim()));
                var c = decoded.IndexOf(':');
                var a = new AuthSpec { Type = "basic" };
                a.Fields["username"] = c >= 0 ? decoded[..c] : decoded;
                a.Fields["password"] = c >= 0 ? decoded[(c + 1)..] : "";
                return a;
            }
            catch (FormatException) { return null; }
        }
        return null;
    }

    static RequestSpec? ParseRaw(string text)
    {
        if (!LooksLikeCurl(text)) return null;
        var tokens = Tokenize(IsCmd(text) ? UnCmd(text) : text);
        if (tokens.Count == 0) return null;

        string? url = null, method = null;
        var headers = new List<KeyValueRow>();
        var data = new List<string>();
        var form = new List<FormRow>();
        var get = false;
        var spec = new RequestSpec();

        for (var i = 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            string Next() => i + 1 < tokens.Count ? tokens[++i] : "";

            // Attached short-option values: -XPOST, -H'x: y', -dfoo
            if (t.Length > 2 && t[0] == '-' && t[1] != '-' && "XHdubFAe".Contains(t[1]))
            {
                tokens.Insert(i + 1, t[2..]);
                t = t[..2];
            }

            switch (t)
            {
                case "-X": case "--request": method = Next().ToUpperInvariant(); break;
                case "-H": case "--header":
                    var h = Next();
                    var colon = h.IndexOf(':');
                    if (colon > 0) headers.Add(new KeyValueRow(h[..colon].Trim(), h[(colon + 1)..].Trim()));
                    break;
                case "-d": case "--data": case "--data-raw": case "--data-binary": case "--data-ascii":
                    data.Add(Next()); break;
                case "--data-urlencode":
                    var du = Next();
                    var eq = du.IndexOf('=');
                    data.Add(eq >= 0 ? du[..eq] + "=" + Uri.EscapeDataString(du[(eq + 1)..]) : Uri.EscapeDataString(du));
                    break;
                case "-F": case "--form": case "--form-string":
                    var f = Next();
                    var feq = f.IndexOf('=');
                    if (feq <= 0) break;
                    var key = f[..feq];
                    var value = f[(feq + 1)..];
                    if (t != "--form-string" && value.StartsWith('@'))
                    {
                        var semi = value.IndexOf(';');
                        form.Add(new FormRow(key, (semi > 0 ? value[1..semi] : value[1..]).Trim('"'), FormRowKind.File));
                    }
                    else form.Add(new FormRow(key, value));
                    break;
                case "-u": case "--user":
                    var u = Next();
                    var c = u.IndexOf(':');
                    spec.Auth.Type = "basic";
                    spec.Auth.Fields["username"] = c >= 0 ? u[..c] : u;
                    spec.Auth.Fields["password"] = c >= 0 ? u[(c + 1)..] : "";
                    break;
                case "-A": case "--user-agent": headers.Add(new KeyValueRow("User-Agent", Next())); break;
                case "-b": case "--cookie": headers.Add(new KeyValueRow("Cookie", Next())); break;
                case "-e": case "--referer": headers.Add(new KeyValueRow("Referer", Next())); break;
                case "-k": case "--insecure": spec.Settings.VerifyTls = false; break;
                case "-L": case "--location": spec.Settings.FollowRedirects = true; break;
                case "-G": case "--get": get = true; break;
                case "-I": case "--head": method ??= "HEAD"; break;
                case "--url": url = Next(); break;
                case "--compressed": break;
                default:
                    if (IgnoredWithValue.Contains(t)) { Next(); break; }
                    if (t.StartsWith('-') && !t.StartsWith("--") && t.Length > 1)
                    {
                        // Bundled flags such as -sSLk
                        foreach (var ch in t[1..])
                        {
                            if (ch == 'k') spec.Settings.VerifyTls = false;
                            else if (ch == 'L') spec.Settings.FollowRedirects = true;
                            else if (ch == 'G') get = true;
                            else if (ch == 'I') method ??= "HEAD";
                        }
                        break;
                    }
                    if (!t.StartsWith('-')) url ??= t;
                    break;
            }
        }
        if (string.IsNullOrWhiteSpace(url)) return null;

        if (get && data.Count > 0)
        {
            url += (url.Contains('?') ? "&" : "?") + string.Join("&", data);
            data.Clear();
        }
        spec.Url = url;
        spec.Headers = headers;
        spec.Params = QueryRows(url);
        spec.Method = method ?? (data.Count > 0 || form.Count > 0 ? "POST" : "GET");

        if (form.Count > 0)
        {
            spec.Body.Mode = BodyMode.FormData;
            spec.Body.FormData = form;
        }
        else if (data.Count > 0)
        {
            var contentType = headers.LastOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value ?? "";
            ApplyBody(spec, contentType, string.Join("&", data));
        }

        spec.Name = NameFor(spec.Method, url);
        return spec;
    }

    internal static string NameFor(string method, string url) =>
        $"{method} {(Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed.AbsolutePath : url)}";

    /// <summary>Puts a body into the request: JSON and XML as raw text, form-encoded as rows, anything else as plain text.</summary>
    internal static void ApplyBody(RequestSpec spec, string contentType, string joined)
    {
        var trimmed = joined.TrimStart();
        if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            spec.Body.Mode = BodyMode.Raw;
            spec.Body.Language = RawLanguage.Json;
            spec.Body.Raw = joined;
        }
        else if (contentType.Contains("xml", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith('<'))
        {
            spec.Body.Mode = BodyMode.Raw;
            spec.Body.Language = RawLanguage.Xml;
            spec.Body.Raw = joined;
        }
        else if (contentType.Length == 0 || contentType.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)
                 && joined.Split('&').All(p => p.Length > 0))
        {
            spec.Body.Mode = BodyMode.UrlEncoded;
            spec.Body.UrlEncoded = joined.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p =>
            {
                var eq = p.IndexOf('=');
                return eq < 0 ? new KeyValueRow(Decode(p), "") : new KeyValueRow(Decode(p[..eq]), Decode(p[(eq + 1)..]));
            }).ToList();
        }
        else
        {
            spec.Body.Mode = BodyMode.Raw;
            spec.Body.Language = RawLanguage.Text;
            spec.Body.Raw = joined;
        }
    }

    public static List<KeyValueRow> QueryRows(string url)
    {
        var q = url.IndexOf('?');
        if (q < 0) return [];
        var query = url[(q + 1)..];
        var hash = query.IndexOf('#');
        if (hash >= 0) query = query[..hash];
        return query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p =>
        {
            var eq = p.IndexOf('=');
            return eq < 0 ? new KeyValueRow(Decode(p), "") : new KeyValueRow(Decode(p[..eq]), Decode(p[(eq + 1)..]));
        }).ToList();
    }

    static string Decode(string s)
    {
        try { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
        catch (UriFormatException) { return s; }
    }

    static bool IsCmd(string text) => text.Contains("^\"") || Regex.IsMatch(text, @"\^\r?\n");

    /// <summary>Windows cmd: drop ^-newline continuations, then ^X becomes X.</summary>
    static string UnCmd(string text)
    {
        // ^ + newline + newline is a literal newline inside a value; ^ + newline alone continues the line.
        text = Regex.Replace(text, @"\^\r?\n\r?\n", "\u0001");
        text = Regex.Replace(text, @"\^\r?\n", " ").Replace('\u0001', '\n');
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '^' && i + 1 < text.Length) { sb.Append(text[++i]); continue; }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    /// <summary>Shell words with bash quoting: '...', "..." with backslash escapes, $'...' ANSI-C strings, \-newline.</summary>
    static List<string> Tokenize(string s)
    {
        var tokens = new List<string>();
        var cur = new StringBuilder();
        var inToken = false;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch == '\\' && i + 1 < s.Length && (s[i + 1] == '\n' || s[i + 1] == '\r'))
            {
                i++;
                if (s[i] == '\r' && i + 1 < s.Length && s[i + 1] == '\n') i++;
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (inToken) { tokens.Add(cur.ToString()); cur.Clear(); inToken = false; }
                continue;
            }
            inToken = true;
            if (ch == '$' && i + 1 < s.Length && s[i + 1] == '\'')
            {
                i += 2;
                while (i < s.Length && s[i] != '\'')
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        var e = s[++i];
                        switch (e)
                        {
                            case 'n': cur.Append('\n'); break;
                            case 't': cur.Append('\t'); break;
                            case 'r': cur.Append('\r'); break;
                            case '0': cur.Append('\0'); break;
                            case 'x' when i + 2 < s.Length:
                                cur.Append((char)Convert.ToInt32(s.Substring(i + 1, 2), 16));
                                i += 2;
                                break;
                            case 'u' when i + 4 < s.Length:
                                cur.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16));
                                i += 4;
                                break;
                            default: cur.Append(e); break;
                        }
                    }
                    else cur.Append(s[i]);
                    i++;
                }
            }
            else if (ch == '\'')
            {
                i++;
                while (i < s.Length && s[i] != '\'') cur.Append(s[i++]);
            }
            else if (ch == '"')
            {
                i++;
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] is '"' or '\\' or '$' or '`') i++;
                    cur.Append(s[i++]);
                }
            }
            else if (ch == '\\' && i + 1 < s.Length)
            {
                cur.Append(s[++i]);
            }
            else cur.Append(ch);
        }
        if (inToken) tokens.Add(cur.ToString());
        return tokens;
    }
}
