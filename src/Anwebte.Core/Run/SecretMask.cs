using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Anwebte.Core.Http;
using Anwebte.Core.State;

namespace Anwebte.Core.Run;

/// <summary>
/// Hides secret values in text meant for people or reports: the value as written and the forms it takes on the way
/// (URL, form and JSON escaping, XML and HTML escaping, and base64, as in Basic auth). Values shorter than
/// <see cref="MinLength"/> are not masked: they would erase ordinary text.
/// </summary>
public sealed partial class SecretMask
{
    public const string Hidden = "••••";
    public const int MinLength = 4;

    readonly HashSet<string> _values = new(StringComparer.Ordinal);
    List<string> _forms = [];
    readonly object _gate = new();

    static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex(@"[A-Za-z0-9+/_-]{8,}={0,2}")]
    private static partial Regex Base64Token();

    public void Add(string? value)
    {
        if (value is null || value.Length < MinLength) return;
        lock (_gate)
        {
            if (!_values.Add(value)) return;
            var forms = new HashSet<string>(_forms, StringComparer.Ordinal)
            {
                value,
                Uri.EscapeDataString(value),
                RequestPreparer.Escape(value),
                Uri.EscapeDataString(value).Replace("%20", "+"),
                JsonSerializer.Serialize(value)[1..^1],
                JsonSerializer.Serialize(value, Relaxed)[1..^1],
                new XText(value).ToString(),
                new XAttribute("a", value).ToString()[3..^1],
                WebUtility.HtmlEncode(value),
            };
            _forms = forms.Where(f => f.Length >= MinLength).OrderByDescending(f => f.Length).ToList();
        }
    }

    public bool IsEmpty { get { lock (_gate) return _values.Count == 0; } }

    public string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        List<string> forms;
        string[] values;
        lock (_gate) { forms = _forms; values = _values.ToArray(); }
        if (values.Length == 0) return text;
        foreach (var f in forms) text = text.Replace(f, Hidden, StringComparison.Ordinal);
        // Base64 hides a value from plain matching (Basic auth, tokens): decode candidates and check them.
        return Base64Token().Replace(text, m =>
        {
            var decoded = TryBase64(m.Value);
            return decoded is not null && values.Any(v => decoded.Contains(v, StringComparison.Ordinal)) ? Hidden : m.Value;
        });
    }

    static string? TryBase64(string token)
    {
        var s = token.Replace('-', '+').Replace('_', '/');
        if (s.Length % 4 != 0) s += new string('=', 4 - s.Length % 4);
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }
        catch (FormatException) { return null; }
    }

    /// <summary>The run with every text a report shows masked: URLs, errors, test names and messages, console lines.</summary>
    public RunResult Mask(RunResult r) => r with
    {
        Name = Mask(r.Name),
        StoppedReason = r.StoppedReason is null ? null : Mask(r.StoppedReason),
        Steps = r.Steps.Select(s => s with
        {
            Name = Mask(s.Name),
            Url = Mask(s.Url),
            Error = s.Error is null ? null : Mask(s.Error),
            Tests = s.Tests.Select(t => t with { Name = Mask(t.Name), Error = t.Error is null ? null : Mask(t.Error) }).ToList(),
            Console = s.Console.Select(c => c with { Text = Mask(c.Text) }).ToList(),
        }).ToList(),
    };

    /// <summary>Every value stored in a vault (auth fields, secret variables, tokens).</summary>
    public static SecretMask FromVault(SecretVault vault)
    {
        var m = new SecretMask();
        foreach (var k in vault.Keys) m.Add(vault.Get(k));
        return m;
    }
}
