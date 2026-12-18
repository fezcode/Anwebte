using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Anwebte.Core.Interop.OpenApi;

/// <summary>
/// An OpenAPI or Swagger document as JSON, read from JSON or YAML with limits (size, depth, alias expansion), and its
/// <c>$ref</c>s: inside the document, or to files beside it (never above its folder, never over the network).
/// </summary>
public sealed partial class OpenApiDocument
{
    public const int MaxBytes = 5 * 1024 * 1024;
    const int MaxDepth = 64;
    const int MaxNodes = 1_000_000;
    // Characters, counted with aliases expanded: a long anchored string repeated by aliases is still bounded.
    const long MaxChars = 50_000_000;
    const int MaxFiles = 100;

    public JsonObject Root { get; }
    readonly string? _dir;
    readonly string? _file;
    readonly Dictionary<string, OpenApiDocument?> _others;
    public List<string> Notes { get; }

    OpenApiDocument(JsonObject root, string? file, Dictionary<string, OpenApiDocument?> others, List<string> notes)
    {
        Root = root;
        _file = file;
        _dir = file is null ? null : Path.GetDirectoryName(Path.GetFullPath(file));
        _others = others;
        Notes = notes;
    }

    /// <summary>Other files read for $refs (each once, by full path).</summary>
    public int LoadedFiles => _others.Values.Count(d => d is not null);
    public bool IsSwagger2 => Root["swagger"] is JsonValue;
    public bool IsOpenApi3 => Root["openapi"] is JsonValue;

    public static bool LooksLikeOpenApi(string text)
    {
        var t = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (t.StartsWith('{'))
        {
            try
            {
                return JsonNode.Parse(t, documentOptions: new JsonDocumentOptions { MaxDepth = 256 }) is JsonObject o
                    && (o["openapi"] is JsonValue || o["swagger"] is JsonValue);
            }
            catch (JsonException) { return false; }
        }
        return TopKey().IsMatch(t);
    }

    [GeneratedRegex(@"^['""]?(openapi|swagger)['""]?\s*:", RegexOptions.Multiline)]
    private static partial Regex TopKey();

    public static OpenApiDocument Parse(string text) => new(ParseRoot(text), null, new(StringComparer.OrdinalIgnoreCase), []);

    public static OpenApiDocument Load(string path) => new(ParseRoot(File.ReadAllText(path)), path, new(StringComparer.OrdinalIgnoreCase), []);

    static JsonObject ParseRoot(string text)
    {
        if (text.Length > MaxBytes) throw new ImportException("The document is larger than 5 MB.");
        var t = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        JsonNode? node;
        if (t.StartsWith('{'))
        {
            try { node = JsonNode.Parse(t, documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth, AllowTrailingCommas = true }); }
            catch (JsonException e) when (e.Message.Contains("depth", StringComparison.OrdinalIgnoreCase)) { throw new ImportException("The document is nested too deeply.", e); }
            catch (JsonException e) { throw new ImportException("The document is not valid JSON: " + e.Message, e); }
        }
        else node = new YamlReader(t).Read();
        return node as JsonObject ?? throw new ImportException("The document is not an object.");
    }

    /// <summary>YAML to JSON: core-schema scalars, anchors and aliases within a node budget, depth capped.</summary>
    sealed class YamlReader(string text)
    {
        readonly Parser _parser = new(new StringReader(text));
        readonly Dictionary<string, (JsonNode? Node, int Size, long Chars)> _anchors = new();
        int _nodes;
        long _chars;

        public JsonNode? Read()
        {
            try
            {
                _parser.Consume<StreamStart>();
                if (_parser.Accept<StreamEnd>(out _)) return null;
                _parser.Consume<DocumentStart>();
                var node = ReadNode(0);
                return node;
            }
            catch (YamlException e) { throw new ImportException($"The YAML is not valid (line {e.Start.Line}): {e.Message}", e); }
        }

        void Count(int n, long chars = 0)
        {
            _nodes += n;
            _chars += chars;
            if (_nodes > MaxNodes || _chars > MaxChars) throw new ImportException("The document is too large once its YAML aliases are expanded.");
        }

        JsonNode? ReadNode(int depth)
        {
            if (depth > MaxDepth) throw new ImportException("The document is nested too deeply.");
            if (_parser.TryConsume<AnchorAlias>(out var alias))
            {
                if (!_anchors.TryGetValue(alias.Value.Value, out var target)) throw new ImportException($"The YAML alias *{alias.Value} is not defined.");
                Count(target.Size, target.Chars);
                return target.Node?.DeepClone();
            }
            if (_parser.TryConsume<Scalar>(out var scalar))
            {
                Count(1, scalar.Value.Length);
                var value = scalar.Style == ScalarStyle.Plain ? Plain(scalar.Value) : JsonValue.Create(scalar.Value);
                if (!scalar.Anchor.IsEmpty) _anchors[scalar.Anchor.Value] = (value?.DeepClone(), 1, scalar.Value.Length);
                return value;
            }
            var before = _nodes;
            var beforeChars = _chars;
            if (_parser.TryConsume<SequenceStart>(out var seq))
            {
                Count(1);
                var array = new JsonArray();
                while (!_parser.TryConsume<SequenceEnd>(out _)) array.Add(ReadNode(depth + 1));
                if (!seq.Anchor.IsEmpty) _anchors[seq.Anchor.Value] = (array.DeepClone(), _nodes - before, _chars - beforeChars);
                return array;
            }
            if (_parser.TryConsume<MappingStart>(out var map))
            {
                Count(1);
                var obj = new JsonObject();
                while (!_parser.TryConsume<MappingEnd>(out _))
                {
                    var key = ReadNode(depth + 1);
                    var k = key switch { null => "null", JsonValue v when v.TryGetValue<string>(out var s) => s, _ => key.ToJsonString() };
                    var value = ReadNode(depth + 1);
                    if (k == "<<" && value is JsonObject merge)
                    {
                        foreach (var (mk, mv) in merge) if (!obj.ContainsKey(mk)) obj[mk] = mv?.DeepClone();
                        continue;
                    }
                    obj[k] = value;
                }
                if (!map.Anchor.IsEmpty) _anchors[map.Anchor.Value] = (obj.DeepClone(), _nodes - before, _chars - beforeChars);
                return obj;
            }
            throw new ImportException("The YAML has a construct that cannot be read here.");
        }

        static JsonNode? Plain(string s)
        {
            switch (s)
            {
                case "" or "~" or "null" or "Null" or "NULL": return null;
                case "true" or "True" or "TRUE": return JsonValue.Create(true);
                case "false" or "False" or "FALSE": return JsonValue.Create(false);
                case ".inf" or ".Inf" or "+.inf": return JsonValue.Create("Infinity");
                case "-.inf" or "-.Inf": return JsonValue.Create("-Infinity");
                case ".nan" or ".NaN": return JsonValue.Create("NaN");
            }
            if (IntPattern().IsMatch(s) && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
            // A number too large for a double stays text (JSON cannot write infinity).
            if (FloatPattern().IsMatch(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)) return JsonValue.Create(d);
            return JsonValue.Create(s);
        }
    }

    [GeneratedRegex(@"^[-+]?[0-9]+$")]
    private static partial Regex IntPattern();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$")]
    private static partial Regex FloatPattern();

    /// <summary>
    /// Follows a <c>$ref</c>. Returns the target and the document it lives in (its own refs resolve from there), or
    /// null with a note when it points outside the folder, over the network, or nowhere.
    /// </summary>
    public (JsonNode? Node, OpenApiDocument Owner) Resolve(string reference)
    {
        var hash = reference.IndexOf('#');
        var file = hash < 0 ? reference : reference[..hash];
        var pointer = hash < 0 ? "" : reference[(hash + 1)..];
        var owner = this;
        if (file.Length > 0)
        {
            if (Uri.TryCreate(file, UriKind.Absolute, out var abs) && !abs.IsFile || file.StartsWith("//", StringComparison.Ordinal))
            {
                Note($"{reference} is on the network and was not fetched.");
                return (null, this);
            }
            var other = Other(file);
            if (other is null) return (null, this);
            owner = other;
        }
        var node = (JsonNode?)owner.Root;
        foreach (var raw in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = Uri.UnescapeDataString(raw).Replace("~1", "/").Replace("~0", "~");
            node = node switch
            {
                JsonObject o => o[part],
                JsonArray a when int.TryParse(part, out var i) && i >= 0 && i < a.Count => a[i],
                _ => null,
            };
            if (node is null) break;
        }
        if (node is null) Note($"{reference} points nowhere.");
        return (node, owner);
    }

    OpenApiDocument? Other(string file)
    {
        if (_dir is null)
        {
            Note($"{file} could not be read (the document was not opened from a file).");
            return null;
        }
        var l = file.Trim();
        var full = Path.GetFullPath(Path.Combine(_dir, l));
        // The folder files may come from is the first document's: every file shares it (and one cache, by full path).
        var root = (_rootDir ??= _dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (_file is not null && full.Equals(Path.GetFullPath(_file), StringComparison.OrdinalIgnoreCase)) return this;
        if (_others.TryGetValue(full, out var known)) return known;
        OpenApiDocument? doc = null;
        var inside = !Path.IsPathRooted(l) && !l.Contains(':') && full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        var ext = Path.GetExtension(full).ToLowerInvariant();
        if (!inside) Note($"{file} is outside the document's folder and was not read.");
        else if (ext is not (".yaml" or ".yml" or ".json")) Note($"{file} is not a .yaml or .json file and was not read.");
        else if (!File.Exists(full)) Note($"{file} was not found.");
        else if (new FileInfo(full).Length > MaxBytes) Note($"{file} is larger than 5 MB and was not read.");
        else if (_others.Count(d => d.Value is not null) >= MaxFiles) Note($"{file} was not read: more than {MaxFiles} files are referenced.");
        else
        {
            try { doc = new OpenApiDocument(ParseRoot(File.ReadAllText(full)), full, _others, Notes) { _rootDir = _rootDir }; }
            catch (ImportException e) { Note($"{file}: {e.Message}"); }
        }
        _others[full] = doc;
        return doc;
    }

    string? _rootDir;

    public void AddNote(string note) => Note(note);

    void Note(string note)
    {
        if (!Notes.Contains(note)) Notes.Add(note);
    }
}
