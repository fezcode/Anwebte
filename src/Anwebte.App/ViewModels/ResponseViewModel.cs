using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Anwebte.Core.Http;
using Anwebte.Core.Query;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed record HeaderRow(string Key, string Value);

public sealed record CookieRow(string Name, string Value, string Domain, string Path, string Expires, bool Secure, bool HttpOnly);

/// <summary>One bar of the timing breakdown: offset and width as fractions of the total.</summary>
public sealed record TimelineBar(string Label, double Start, double Width, string Text, string BrushKey);

/// <summary>One exchange in the Timeline tab: a redirect step or the final response.</summary>
public sealed record HopRow(int Index, string Method, string Url, string StatusText, string StatusBrushKey, IReadOnlyList<TimelineBar> Bars,
    string TimeText, CertificateInfo? Certificate)
{
    public bool HasCertificate => Certificate is not null;
    public string CertificateExpiry => Certificate is null ? "" : Certificate.NotAfter < DateTimeOffset.UtcNow
        ? "expired " + Certificate.NotAfter.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)
        : $"expires in {(int)(Certificate.NotAfter - DateTimeOffset.UtcNow).TotalDays} days ({Certificate.NotAfter.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)})";
    public string Names => Certificate is null ? "" : string.Join(", ", Certificate.SubjectAltNames);
    public string ChainText => Certificate is null ? "" : string.Join("  →  ", Certificate.Chain);
    public bool HasPolicyErrors => Certificate is { PolicyErrors: not "None" };
}

/// <summary>A test result row in the Tests tab.</summary>
public sealed record TestRow(string Name, bool Passed, bool Skipped, string? Error, string Source)
{
    public string StatusText => Skipped ? "SKIP" : Passed ? "PASS" : "FAIL";
    public string BrushKey => Skipped ? "MutedInk" : Passed ? "StatusOk" : "StatusServerError";
    public bool HasError => !string.IsNullOrEmpty(Error);
}

public sealed class JsonTreeNode(string key, string preview, string kind, IReadOnlyList<JsonTreeNode> children)
{
    public string Key { get; } = key;
    public string Preview { get; } = preview;
    /// <summary>object, array, string, number, bool, null — picks the preview color.</summary>
    public string Kind { get; } = kind;
    public IReadOnlyList<JsonTreeNode> Children { get; } = children;
}

/// <summary>A response as the response pane shows it. Heavy work (decode, format, tree) runs in <see cref="LoadAsync"/> off the UI thread.</summary>
public sealed partial class ResponseViewModel : ObservableObject, IDisposable
{
    public const int MaxDisplayChars = 10_000_000;
    const int TreeLimitChars = 5_000_000;
    const int HexBytes = 64 * 1024;

    JsonNode? _jsonRoot;
    XDocument? _xml;

    public ResponseViewModel(ResponseResult result, bool isExample = false)
    {
        Result = result;
        IsExample = isExample;
        Headers = result.Headers;
        Cookies = result.Headers.Where(h => h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)).Select(h => ParseCookie(h.Value)).ToList();
        TimelineBars = BuildTimeline(result.Timings);
        HopRows = result.Hops.Select((h, i) => new HopRow(i + 1, h.Method, h.Url,
            h.Status is { } st ? $"{st} {h.Reason}".Trim() : "No response",
            h.Status switch { null => "StatusServerError", < 300 => "StatusOk", < 400 => "StatusRedirect", < 500 => "StatusClientError", _ => "StatusServerError" },
            BuildTimeline(h.Timings), FormatTime(h.Timings.Total), h.Certificate)).ToList();
        var ct = result.Body?.ContentType?.ToLowerInvariant() ?? "";
        Language = ct.Contains("json") ? "json" : ct.Contains("xml") ? "xml" : ct.Contains("html") ? "html" : ct.Contains("javascript") ? "javascript" : "text";
        IsBinary = result.Body?.IsBinary == true;
    }

    public ResponseResult Result { get; }
    /// <summary>A saved example shown in the pane, not a live response.</summary>
    public bool IsExample { get; }

    public static ResponseViewModel FromExample(Anwebte.Core.Model.ExampleSpec example)
    {
        var headers = example.Headers.Where(h => h.Enabled).Select(h => new KeyValuePair<string, string>(h.Key, h.Value)).ToList();
        var contentType = headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value
            ?? example.Language switch { "json" => "application/json", "xml" => "application/xml", "html" => "text/html", "javascript" => "text/javascript", _ => "text/plain" };
        var result = new ResponseResult
        {
            Status = example.Status, Reason = example.Reason, Headers = headers, Method = example.Request?.Method ?? "GET",
            ResolvedUrl = example.Request?.Url ?? "", Body = ResponseBody.FromText(example.Body, contentType),
        };
        return new ResponseViewModel(result, isExample: true);
    }
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }
    public IReadOnlyList<CookieRow> Cookies { get; }
    public IReadOnlyList<TimelineBar> TimelineBars { get; }
    public IReadOnlyList<HopRow> HopRows { get; }
    public bool HasRedirects => HopRows.Count > 1;
    public IReadOnlyList<KeyValuePair<string, string>> RequestHeaders => Result.RequestHeaders;
    public IReadOnlyList<HeaderRow> HeaderRows => Headers.Select(h => new HeaderRow(h.Key, h.Value)).ToList();
    public IReadOnlyList<HeaderRow> RequestHeaderRows => RequestHeaders.Select(h => new HeaderRow(h.Key, h.Value)).ToList();
    public string Language { get; private set; }
    public bool IsBinary { get; }
    public bool IsError => Result.IsError;

    [ObservableProperty] bool _canPretty;
    [ObservableProperty] bool _isLarge;
    [ObservableProperty] bool _isLoading;
    [ObservableProperty] string _view = "raw";
    [ObservableProperty] string? _prettyText;
    [ObservableProperty] string? _rawText;
    [ObservableProperty] string? _hexText;
    [ObservableProperty] IReadOnlyList<JsonTreeNode> _tree = [];
    [ObservableProperty] string _filter = "";
    [ObservableProperty] string _filterStatus = "";
    [ObservableProperty] string? _filteredText;
    /// <summary>"SOAP Fault code: reason" when the body is a SOAP Fault, else null.</summary>
    [ObservableProperty] string? _soapFaultText;

    /// <summary>Test results of the send (scripts, assertions); set by the request tab.</summary>
    [ObservableProperty] IReadOnlyList<TestRow> _tests = [];
    public bool HasTests => Tests.Count > 0;
    public string TestsHeader => Tests.Count == 0 ? "Tests" : $"Tests {Tests.Count(t => t.Passed)}/{Tests.Count(t => !t.Skipped)}";
    public bool AllTestsPassed => Tests.All(t => t.Passed || t.Skipped);
    partial void OnTestsChanged(IReadOnlyList<TestRow> value)
    {
        OnPropertyChanged(nameof(HasTests));
        OnPropertyChanged(nameof(TestsHeader));
        OnPropertyChanged(nameof(AllTestsPassed));
    }

    /// <summary>The Diff tab; set by the request tab once the body is loaded.</summary>
    [ObservableProperty] ResponseDiffViewModel? _diff;

    public bool HasTree => Tree.Count > 0;
    public bool IsTreeView => View == "tree";
    public bool IsPreviewView => View is "preview" or "visualize";
    public bool IsVisualizeView => View == "visualize";
    public bool IsTextView => View is not "tree" and not "preview" and not "visualize";

    /// <summary>The HTML a test script made with pm.visualizer.set, shown in the Visualize view.</summary>
    [ObservableProperty] string? _visualization;
    public const int MaxVisualizationChars = 10_000_000;
    public bool CanVisualize => Visualization is { Length: > 0 and <= MaxVisualizationChars };

    /// <summary>A note when the template is too large, or asks for the network (which the visualizer never reaches).</summary>
    public string? VisualizationNote => Visualization switch
    {
        { Length: > MaxVisualizationChars } => "This visualization is too large to show (over 10 million characters).",
        { } v when System.Text.RegularExpressions.Regex.IsMatch(v,
            @"(src|href|srcset)\s*=\s*[""']?\s*(https?:)?//|\b(new\s+WebSocket|fetch\s*\(|XMLHttpRequest|EventSource|sendBeacon|RTCPeerConnection)|url\(\s*[""']?\s*(https?:)?//|@import",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            => "This visualization tries to reach the network, which ANWEBTE never allows: make the template self-contained (inline scripts and styles).",
        _ => null,
    };

    partial void OnVisualizationChanged(string? value)
    {
        OnPropertyChanged(nameof(CanVisualize));
        OnPropertyChanged(nameof(VisualizationNote));
        if (value is null && View == "visualize") View = "pretty";
    }
    /// <summary>HTML bodies (that fit in memory) can be rendered, offline and with scripts off.</summary>
    public bool CanPreview => Language == "html" && !IsBinary && !IsLarge && RawText is not null && RawText.Length <= MaxPreviewChars;
    public const int MaxPreviewChars = 1_500_000;
    public string FilterHint => Language == "xml" ? "XPath, e.g. //item/name" : "JSONPath, e.g. $.items[*].id";
    public bool CanFilter => Language is "json" or "xml" && !IsLarge && !IsBinary;

    public string DisplayText => Filter.Trim().Length > 0 && FilteredText is not null ? FilteredText : View switch
    {
        "pretty" => PrettyText ?? RawText ?? "",
        "hex" => HexText ?? "",
        _ => RawText ?? "",
    };

    partial void OnViewChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(IsTreeView));
        OnPropertyChanged(nameof(IsTextView));
        OnPropertyChanged(nameof(IsPreviewView));
    }

    partial void OnPrettyTextChanged(string? value) => OnPropertyChanged(nameof(DisplayText));
    partial void OnRawTextChanged(string? value) => OnPropertyChanged(nameof(DisplayText));
    partial void OnHexTextChanged(string? value) => OnPropertyChanged(nameof(DisplayText));
    partial void OnTreeChanged(IReadOnlyList<JsonTreeNode> value) => OnPropertyChanged(nameof(HasTree));
    partial void OnFilterChanged(string value) => ApplyFilter();

    // ---- status line ----

    /// <summary>A gRPC response: its status is a gRPC code (0 is OK), not an HTTP one.</summary>
    public bool IsGrpc => Result.Method == Core.Model.RequestKinds.Tag(Core.Model.RequestKinds.Grpc, "");

    public string StatusText => Result.ErrorKind switch
    {
        ErrorKind.None when IsGrpc => $"{Result.Reason} {Result.Status}",
        ErrorKind.None => $"{Result.Status} {Result.Reason}".Trim(),
        ErrorKind.Cancelled => "Cancelled",
        ErrorKind.Timeout => "Timed out",
        _ => "Error",
    };

    public string StatusClass => Result.ErrorKind != ErrorKind.None ? "error" : IsGrpc ? (Result.Status == 0 ? "ok" : "client_error") : Result.Status switch
    {
        < 300 => "ok",
        < 400 => "redirect",
        < 500 => "client_error",
        _ => "server_error",
    };

    public string StatusBrushKey => StatusClass switch
    {
        "ok" => "StatusOk",
        "redirect" => "StatusRedirect",
        "client_error" => "StatusClientError",
        _ => "StatusServerError",
    };

    public string TimeText => FormatTime(Result.Timings.Total);
    public string SizeText => FormatSize(Result.Body?.Length ?? 0);
    public string HttpVersionText => Result.HttpVersion is { } v ? $"HTTP/{(v.Minor == 0 && v.Major > 1 ? v.Major.ToString(CultureInfo.InvariantCulture) : v.ToString(2))}" : "";

    public string ErrorText
    {
        get
        {
            if (!Result.IsError) return "";
            var host = Uri.TryCreate(Result.ResolvedUrl, UriKind.Absolute, out var u) ? u.Host : Result.ResolvedUrl;
            return Result.ErrorKind switch
            {
                ErrorKind.Dns => $"Could not resolve host {host}. Check the URL and your network.",
                ErrorKind.Refused => $"{host} refused the connection. Is the server running on that port?",
                ErrorKind.Timeout => Result.ErrorMessage ?? "No response in time.",
                ErrorKind.Tls => $"TLS handshake failed: {Result.ErrorMessage}. Turn off certificate verification in Settings for self-signed servers.",
                ErrorKind.Cancelled => "The request was cancelled.",
                ErrorKind.Protocol => $"The server's response could not be read: {Result.ErrorMessage}",
                _ => Result.ErrorMessage ?? "The request failed.",
            };
        }
    }

    public static string FormatTime(TimeSpan t) => t.TotalMilliseconds < 1000
        ? $"{Math.Round(t.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)} ms"
        : $"{t.TotalSeconds.ToString("0.##", CultureInfo.InvariantCulture)} s";

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{(bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)} KB",
        < 1024L * 1024 * 1024 => $"{(bytes / 1024.0 / 1024).ToString("0.#", CultureInfo.InvariantCulture)} MB",
        _ => $"{(bytes / 1024.0 / 1024 / 1024).ToString("0.##", CultureInfo.InvariantCulture)} GB",
    };

    static IReadOnlyList<TimelineBar> BuildTimeline(Timings t)
    {
        var total = Math.Max(t.Total.TotalMilliseconds, 0.001);
        var parts = new (string Label, TimeSpan Span, string Brush)[]
        {
            ("DNS", t.Dns, "MethodPut"), ("Connect", t.Connect, "MethodPatch"), ("TLS", t.Tls, "MethodHead"),
            ("Wait", t.Wait, "SignalFill"), ("Download", t.Download, "StatusOk"),
        };
        var bars = new List<TimelineBar>();
        var offset = 0.0;
        foreach (var (label, span, brush) in parts)
        {
            var w = span.TotalMilliseconds / total;
            bars.Add(new TimelineBar(label, Math.Min(offset, 1), Math.Max(w, 0), FormatTime(span), brush));
            offset += w;
        }
        return bars;
    }

    static CookieRow ParseCookie(string header)
    {
        var parts = header.Split(';').Select(p => p.Trim()).ToList();
        var nv = parts[0].Split('=', 2);
        string Attr(string name) => parts.Skip(1).Select(p => p.Split('=', 2)).FirstOrDefault(a => a[0].Equals(name, StringComparison.OrdinalIgnoreCase)) is { Length: 2 } a ? a[1] : "";
        bool Flag(string name) => parts.Skip(1).Any(p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
        var expires = Attr("Expires");
        if (expires.Length == 0 && Attr("Max-Age") is { Length: > 0 } maxAge) expires = $"in {maxAge} s";
        return new CookieRow(nv[0], nv.Length > 1 ? nv[1] : "", Attr("Domain"), Attr("Path"), expires, Flag("Secure"), Flag("HttpOnly"));
    }

    // ---- body ----

    public async Task LoadAsync()
    {
        if (Result.Body is not { } body) return;
        IsLoading = true;
        var language = Language;
        var r = await Task.Run(() => Decode(body, language));
        RawText = r.Raw;
        HexText = r.Hex;
        PrettyText = r.Pretty;
        IsLarge = r.Large;
        CanPretty = r.Pretty is not null;
        Tree = r.Tree;
        _jsonRoot = r.Json;
        _xml = r.Xml;
        View = IsBinary ? "hex" : CanPretty ? "pretty" : "raw";
        IsLoading = false;
        if (Language == "xml" && RawText is { } xml && Core.Soap.SoapFault.TryRead(xml) is { } fault)
            SoapFaultText = $"SOAP Fault {fault.Code}: {fault.Reason}".Replace(" : ", ": ");
        OnPropertyChanged(nameof(CanFilter));
        OnPropertyChanged(nameof(CanPreview));
    }

    sealed record Decoded(string? Raw, string? Hex, string? Pretty, bool Large, IReadOnlyList<JsonTreeNode> Tree, JsonNode? Json, XDocument? Xml);

    static Decoded Decode(ResponseBody body, string language)
    {
        if (body.IsBinary) return new Decoded(null, Hex(body.Head(HexBytes)), null, body.Length > HexBytes, [], null, null);
        var text = body.ReadText(MaxDisplayChars + 1);
        var large = text.Length > MaxDisplayChars;
        if (large) text = text[..MaxDisplayChars];
        string? pretty = null;
        IReadOnlyList<JsonTreeNode> tree = [];
        JsonNode? json = null;
        XDocument? xml = null;
        if (!large && language == "json" && JsonPretty.TryFormat(text, out var p))
        {
            pretty = p;
            try
            {
                json = JsonNode.Parse(text);
                if (text.Length <= TreeLimitChars)
                {
                    using var doc = JsonDocument.Parse(text);
                    tree = Children(doc.RootElement);
                }
            }
            catch (JsonException) { pretty = null; }
        }
        else if (!large && language == "xml")
        {
            try
            {
                xml = XDocument.Parse(text, LoadOptions.None);
                pretty = xml.Root?.ToString(SaveOptions.None).Replace("\r\n", "\n");
            }
            catch (XmlException) { }
        }
        return new Decoded(text, null, pretty, large, tree, json, xml);
    }

    static IReadOnlyList<JsonTreeNode> Children(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().Select(p => Node(p.Name, p.Value)).ToList(),
        JsonValueKind.Array => e.EnumerateArray().Select((v, i) => Node(i.ToString(CultureInfo.InvariantCulture), v)).ToList(),
        _ => [],
    };

    static JsonTreeNode Node(string key, JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Object => new JsonTreeNode(key, "{" + v.EnumerateObject().Count() + "}", "object", Children(v)),
        JsonValueKind.Array => new JsonTreeNode(key, "[" + v.GetArrayLength() + "]", "array", Children(v)),
        JsonValueKind.String => new JsonTreeNode(key, v.GetRawText(), "string", []),
        JsonValueKind.Number => new JsonTreeNode(key, v.GetRawText(), "number", []),
        JsonValueKind.True or JsonValueKind.False => new JsonTreeNode(key, v.GetRawText(), "bool", []),
        _ => new JsonTreeNode(key, "null", "null", []),
    };

    public static string Hex(byte[] bytes)
    {
        var sb = new StringBuilder();
        for (var off = 0; off < bytes.Length; off += 16)
        {
            var line = bytes.AsSpan(off, Math.Min(16, bytes.Length - off));
            sb.Append(off.ToString("X8", CultureInfo.InvariantCulture)).Append("  ");
            var hex = string.Join(' ', line.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
            sb.Append(hex.PadRight(47)).Append("  |");
            foreach (var b in line) sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            sb.Append("|\n");
        }
        return sb.ToString().TrimEnd('\n');
    }

    void ApplyFilter()
    {
        var f = Filter.Trim();
        FilterStatus = "";
        FilteredText = null;
        if (f.Length == 0)
        {
            OnPropertyChanged(nameof(DisplayText));
            return;
        }
        try
        {
            if (_jsonRoot is not null || Language == "json")
            {
                var matches = JsonPath.Select(_jsonRoot, f);
                if (matches.Count == 0) { FilterStatus = "No match"; FilteredText = ""; }
                else
                {
                    var node = JsonPath.IsMulti(f) || matches.Count > 1 ? new JsonArray(matches.Select(m => m?.DeepClone()).ToArray()) : matches[0];
                    FilteredText = node is null ? "null" : Pretty(node);
                    FilterStatus = matches.Count == 1 ? "1 match" : $"{matches.Count} matches";
                }
            }
            else if (_xml is not null)
            {
                var result = _xml.XPathEvaluate(f);
                var items = result is IEnumerable<object> seq ? seq.Select(o => o.ToString() ?? "").ToList() : [Convert.ToString(result, CultureInfo.InvariantCulture) ?? ""];
                FilteredText = string.Join("\n", items).Replace("\r\n", "\n");
                FilterStatus = items.Count == 0 ? "No match" : items.Count == 1 ? "1 match" : $"{items.Count} matches";
            }
        }
        catch (Exception e) when (e is JsonPath.JsonPathException or XPathException or ArgumentException)
        {
            FilterStatus = e.Message;
            FilteredText = "";
        }
        OnPropertyChanged(nameof(DisplayText));
    }

    static string Pretty(JsonNode node) => JsonPretty.TryFormat(node.ToJsonString(new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    }), out var p) ? p : node.ToJsonString();

    public void Dispose() => Result.Body?.Dispose();
}
