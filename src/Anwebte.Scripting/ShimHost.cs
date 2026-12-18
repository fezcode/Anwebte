using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Anwebte.Core.Run;
using Anwebte.Core.Scripting;
using Jint;
using Jint.Native;
using Jint.Native.Object;

namespace Anwebte.Scripting;

/// <summary>The C# halves of the Node-ish shims (Buffer, atob/btoa, URL, csv-parse, xml2js, cheerio, pm.require).</summary>
internal sealed partial class ShimHost(Engine engine, ScriptContext ctx)
{
    readonly List<INode> _nodes = new();
    readonly Dictionary<INode, int> _ids = new(ReferenceEqualityComparer.Instance);
    public const int MaxXmlDepth = 256;

    public void Install()
    {
        var s = (ObjectInstance)engine.Evaluate("({})");
        void Fn(string name, Delegate d) => s.Set(name, JsValue.FromObject(engine, d));
        Fn("randomBytes", new Func<int, string>(n => Convert.ToBase64String(RandomNumberGenerator.GetBytes(Math.Clamp(n, 0, 65536)))));
        Fn("btoa", new Func<string, string>(Btoa));
        Fn("atob", new Func<string, string>(Atob));
        Fn("utf8ToLatin1", new Func<string, string>(t => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(t))));
        Fn("latin1ToUtf8", new Func<string, string>(t => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(t))));
        Fn("url", new Func<string, string?, string>(ParseUrl));
        Fn("csv", new Func<string, string, string>((t, d) =>
        {
            try { return JsonSerializer.Serialize(Csv.Parse(t, d.Length > 0 ? d[0] : ',')); }
            catch (Csv.CsvException e) { throw Err("CSV: " + e.Message); }
        }));
        Fn("xml", new Func<string, string, string>(XmlToJson));
        Fn("htmlLoad", new Func<string, int>(HtmlLoad));
        Fn("htmlSelect", new Func<string, string, string>(HtmlSelect));
        Fn("htmlText", new Func<string, string>(ids => string.Concat(Ids(ids).Select(n => n.TextContent))));
        Fn("htmlInner", new Func<int, string>(id => _nodes[id] is IElement e ? e.InnerHtml : _nodes[id].TextContent));
        Fn("htmlOuter", new Func<int, string>(id => _nodes[id] switch { IElement e => e.OuterHtml, IDocument d => d.DocumentElement.OuterHtml, var n => n.TextContent }));
        Fn("htmlNode", new Func<int, string>(NodeJson));
        Fn("htmlNodes", new Func<string, string>(ids => "[" + string.Join(",", (JsonSerializer.Deserialize<int[]>(ids) ?? []).Where(i => i >= 0 && i < _nodes.Count).Select(NodeJson)) + "]"));
        Fn("htmlChildren", new Func<string, string, string>((ids, sel) => Json(Ids(ids).OfType<IParentNode>().SelectMany(p => p.Children)
            .Where(c => sel.Length == 0 || c.Matches(sel)).Select(Id))));
        Fn("htmlParent", new Func<string, string>(ids => Json(Ids(ids).Select(n => n.ParentElement).OfType<IElement>().Distinct().Select(Id))));
        Fn("htmlMatches", new Func<int, string, bool>((id, sel) => _nodes[id] is IElement e && e.Matches(sel)));
        Fn("htmlSetAttr", new Action<int, string, string>((id, k, v) => (_nodes[id] as IElement)?.SetAttribute(k, v)));
        Fn("pkg", new Func<string, JsValue>(Package));
        engine.SetValue("__s", s);
    }

    /// <summary>An Error (or TypeError) the script can catch and read .message from.</summary>
    Jint.Runtime.JavaScriptException Err(string message, bool type = false) =>
        new(type ? engine.Intrinsics.TypeError : engine.Intrinsics.Error, message);

    static string Json(IEnumerable<int> ids) => JsonSerializer.Serialize(ids);

    string Btoa(string latin1)
    {
        if (latin1.Any(c => c > 0xFF)) throw Err("btoa() takes only Latin-1 characters; use Buffer.from(text).toString('base64') for others");
        return Convert.ToBase64String(Encoding.Latin1.GetBytes(latin1));
    }

    string Atob(string b64)
    {
        try { return Encoding.Latin1.GetString(Convert.FromBase64String(Pad(b64.Trim().Replace('-', '+').Replace('_', '/')))); }
        catch (FormatException) { throw Err("the string to atob() is not valid base64"); }
    }

    static string Pad(string s) => s.Length % 4 == 0 ? s : s + new string('=', 4 - s.Length % 4);

    string ParseUrl(string text, string? baseUrl)
    {
        Uri? uri;
        if (baseUrl is { Length: > 0 } && Uri.TryCreate(baseUrl, UriKind.Absolute, out var b)) Uri.TryCreate(b, text, out uri);
        else Uri.TryCreate(text, UriKind.Absolute, out uri);
        if (uri is null) throw Err($"Invalid URL: {text}", type: true);
        var userInfo = uri.UserInfo.Split(':', 2);
        return JsonSerializer.Serialize(new
        {
            protocol = uri.Scheme + ":",
            username = Uri.UnescapeDataString(userInfo[0]),
            password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "",
            hostname = uri.IdnHost,
            port = uri.IsDefaultPort ? "" : uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            pathname = uri.AbsolutePath,
            search = uri.Query,
            hash = uri.Fragment,
        });
    }

    // ---- xml2js ----

    string XmlToJson(string xml, string optionsJson)
    {
        var o = JsonNode.Parse(optionsJson) as JsonObject ?? new JsonObject();
        bool Opt(string k, bool d) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : d;
        var explicitArray = Opt("explicitArray", true);
        var ignoreAttrs = Opt("ignoreAttrs", false);
        var explicitRoot = Opt("explicitRoot", true);
        var trim = Opt("trim", false);
        var mergeAttrs = Opt("mergeAttrs", false);
        var doc = new XmlDocument { XmlResolver = null };
        try
        {
            // The conversion recurses per level: refuse documents nested deeper than any real payload first.
            using (var probe = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                while (probe.Read())
                    if (probe.Depth > MaxXmlDepth) throw Err($"XML: the document is nested more than {MaxXmlDepth} levels deep.");
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc.Load(reader);
        }
        catch (XmlException e) { throw Err("XML: " + e.Message); }
        var root = doc.DocumentElement ?? throw Err("XML: the document has no root element.");

        JsonNode? Element(XmlElement e)
        {
            var obj = new JsonObject();
            if (!ignoreAttrs && e.Attributes.Count > 0)
            {
                var attrs = new JsonObject();
                foreach (XmlAttribute a in e.Attributes)
                {
                    if (mergeAttrs) obj[a.Name] = explicitArray ? new JsonArray(JsonValue.Create(a.Value)) : JsonValue.Create(a.Value);
                    else attrs[a.Name] = a.Value;
                }
                if (!mergeAttrs) obj["$"] = attrs;
            }
            var text = new StringBuilder();
            var children = new List<XmlElement>();
            foreach (XmlNode n in e.ChildNodes)
            {
                if (n is XmlElement ce) children.Add(ce);
                else if (n is XmlText or XmlCDataSection or XmlWhitespace or XmlSignificantWhitespace) text.Append(n.Value);
            }
            var t = trim ? text.ToString().Trim() : text.ToString();
            foreach (var group in children.GroupBy(c => c.Name))
            {
                var values = group.Select(Element).ToList();
                obj[group.Key] = explicitArray || values.Count > 1 ? new JsonArray(values.ToArray()) : values[0];
            }
            if (obj.Count == 0) return JsonValue.Create(children.Count == 0 && t.Trim().Length == 0 ? "" : t);
            if (t.Trim().Length > 0) obj["_"] = t;
            return obj;
        }

        var value = Element(root);
        var result = explicitRoot ? new JsonObject { [root.Name] = value } : value;
        return result?.ToJsonString() ?? "null";
    }

    // ---- cheerio over AngleSharp ----

    int Id(INode n)
    {
        if (_ids.TryGetValue(n, out var i)) return i;
        _nodes.Add(n);
        _ids[n] = _nodes.Count - 1;
        return _nodes.Count - 1;
    }

    IEnumerable<INode> Ids(string json) => (JsonSerializer.Deserialize<int[]>(json) ?? []).Where(i => i >= 0 && i < _nodes.Count).Select(i => _nodes[i]);

    int HtmlLoad(string html) => Id(new HtmlParser().ParseDocument(html));

    string HtmlSelect(string scopeIds, string selector)
    {
        try
        {
            var found = Ids(scopeIds).OfType<IParentNode>().SelectMany(p => p.QuerySelectorAll(selector)).Distinct();
            return Json(found.Select(Id));
        }
        catch (AngleSharp.Dom.DomException e) { throw Err($"{selector} is not a valid selector ({e.Message})"); }
    }

    string NodeJson(int id)
    {
        var n = _nodes[id];
        if (n is IElement e)
            return JsonSerializer.Serialize(new
            {
                type = "tag", name = e.LocalName, tagName = e.LocalName,
                attribs = e.Attributes.ToDictionary(a => a.Name, a => a.Value),
            });
        return JsonSerializer.Serialize(new { type = n is IDocument ? "root" : "text", name = (string?)null, tagName = (string?)null, attribs = new Dictionary<string, string>(), data = n.TextContent });
    }

    // ---- pm.require ----

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]*$")]
    private static partial Regex PackageName();

    JsValue Package(string name)
    {
        if (name.StartsWith("npm:", StringComparison.Ordinal) || name.StartsWith("jsr:", StringComparison.Ordinal))
            throw Err($"{name}: npm packages are not available offline. ANWEBTE bundles chai, lodash, moment, crypto-js, ajv, tv4, uuid, cheerio, xml2js and csv-parse; your own modules go in the workspace's packages folder.");
        var bare = name.StartsWith('@') && name.IndexOf('/') is var slash and > 0 ? name[(slash + 1)..] : name;
        if (!PackageName().IsMatch(bare)) throw Err($"\"{name}\" is not a package name; packages are files in the workspace's packages folder, like packages/helpers.js.");
        var file = ctx.PackagesDir is { } dir ? Path.Combine(dir, bare + ".js") : null;
        if (file is null || !File.Exists(file))
            throw Err($"Package \"{name}\" was not found: put it in the workspace's packages folder as {bare}.js.");
        return File.ReadAllText(file);
    }
}
