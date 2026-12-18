using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anwebte.Core.Interop;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;
using Google.Protobuf.Reflection;
using CompletionItem = Anwebte.Core.GraphQL.CompletionItem;

namespace Anwebte.Protocols.Grpc;

/// <summary>Field-name and enum completion inside a JSON message body, from the method's input type.</summary>
public static class ProtoCompletion
{
    sealed class Frame
    {
        public bool IsObject;
        public MessageDescriptor? Type;          // object frames: the message (null: a map or unknown)
        public FieldDescriptor? ArrayField;      // array frames: the repeated field
        public readonly HashSet<string> Keys = new();
        public string? Key;                      // object frames: the key whose value comes next
        public bool ExpectKey = true;
    }

    /// <summary>Suggestions at <paramref name="cursor"/>; <paramref name="replaceStart"/> is where the word being typed starts.</summary>
    public static IReadOnlyList<CompletionItem> At(MessageDescriptor type, string text, int cursor, out int replaceStart)
    {
        cursor = Math.Clamp(cursor, 0, text.Length);
        replaceStart = cursor;
        var stack = new Stack<Frame>();
        int? stringStart = null;
        var i = 0;
        for (; i < cursor; i++)
        {
            var c = text[i];
            if (stringStart is { } start)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"')
                {
                    var s = text[(start + 1)..i];
                    stringStart = null;
                    if (stack.TryPeek(out var f) && f.IsObject && f.ExpectKey) { f.Key = s; f.Keys.Add(s); f.ExpectKey = false; }
                }
                continue;
            }
            switch (c)
            {
                case '"': stringStart = i; break;
                case '{': stack.Push(new Frame { IsObject = true, Type = ChildMessage(stack, type) }); break;
                case '[': stack.Push(new Frame { ArrayField = stack.TryPeek(out var p) && p.IsObject && p.Key is { } k ? Field(p.Type, k) : null }); break;
                case '}': case ']': if (stack.Count > 0) stack.Pop(); break;
                case ',': if (stack.TryPeek(out var top) && top.IsObject) { top.ExpectKey = true; top.Key = null; } break;
            }
        }
        if (!stack.TryPeek(out var frame) || !frame.IsObject) return [];

        if (stringStart is { } open)
        {
            var partial = text[(open + 1)..cursor];
            replaceStart = open + 1;
            if (frame.ExpectKey) return Fields(frame, partial);
            // Inside a value string: enum names.
            return frame.Key is { } key && Field(frame.Type, key) is { FieldType: FieldType.Enum } ef ? Enums(ef, partial) : [];
        }
        // Between tokens.
        var word = 0;
        while (cursor - word - 1 >= 0 && (char.IsLetterOrDigit(text[cursor - word - 1]) || text[cursor - word - 1] == '_')) word++;
        replaceStart = cursor - word;
        var typed = text.Substring(replaceStart, word);
        if (frame.ExpectKey) return Fields(frame, typed);
        return frame.Key is { } k2 && Field(frame.Type, k2) is { FieldType: FieldType.Enum } en ? Enums(en, typed) : [];
    }

    static MessageDescriptor? ChildMessage(Stack<Frame> stack, MessageDescriptor root)
    {
        if (stack.Count == 0) return root;
        var parent = stack.Peek();
        FieldDescriptor? f = parent.IsObject ? (parent.Key is { } k ? Field(parent.Type, k) : null) : parent.ArrayField;
        if (f is null) return null;
        if (f.IsMap) return parent.IsObject ? null : null;
        if (f.FieldType != FieldType.Message) return null;
        return f.MessageType;
    }

    static FieldDescriptor? Field(MessageDescriptor? t, string key) =>
        t is null ? null : t.FindFieldByName(key) ?? t.Fields.InDeclarationOrder().FirstOrDefault(f => f.JsonName == key);

    static IReadOnlyList<CompletionItem> Fields(Frame frame, string prefix) => frame.Type is not { } t || t.FullName.StartsWith("google.protobuf.", StringComparison.Ordinal) ? [] :
        t.Fields.InDeclarationOrder()
            .Where(f => !frame.Keys.Contains(f.JsonName) && !frame.Keys.Contains(f.Name) && f.JsonName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(f => new CompletionItem(f.JsonName, Describe(f), "field")).ToList();

    static IReadOnlyList<CompletionItem> Enums(FieldDescriptor f, string prefix) =>
        f.EnumType.Values.Where(v => v.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(v => new CompletionItem(v.Name, $"{f.EnumType.Name} = {v.Number}", "enum")).ToList();

    static string Describe(FieldDescriptor f)
    {
        var type = f.IsMap ? $"map<{TypeName(f.MessageType.FindFieldByNumber(1))}, {TypeName(f.MessageType.FindFieldByNumber(2))}>" : TypeName(f);
        return (f.IsRepeated && !f.IsMap ? "repeated " : "") + type + (f.RealContainingOneof is { } o ? $" (oneof {o.Name})" : "");
    }

    static string TypeName(FieldDescriptor f) => f.FieldType switch
    {
        FieldType.Message => f.MessageType.FullName,
        FieldType.Enum => f.EnumType.FullName,
        _ => f.FieldType.ToString().ToLowerInvariant(),
    };
}

/// <summary>Turns .proto files into a collection per service with a request per method.</summary>
public static class ProtoImporter
{
    public static ImportReport Import(IReadOnlyList<string> files, IReadOnlyList<string> importDirs, WorkspaceStore store)
    {
        var set = ProtoSet.Load(files, importDirs);
        var root = Path.GetFullPath(store.Workspace.Root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        // Inside the workspace a path is kept relative (the workspace moves with its protos); outside it, absolute.
        string Keep(string p)
        {
            var full = Path.GetFullPath(p);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..].Replace('\\', '/') : full;
        }
        var protoFiles = files.Select(Keep).ToList();
        var dirs = importDirs.Select(Keep).ToList();
        var report = new ImportReport();
        foreach (var service in set.Services)
        {
            var collection = store.CreateCollection(service.FullName);
            report.Collections++;
            foreach (var m in service.Methods)
            {
                var spec = new RequestSpec { Kind = RequestKinds.Grpc, Url = "{{grpc_url}}" };
                spec.Grpc = new GrpcSpec { Service = service.FullName, Method = m.Name, ProtoFiles = new(protoFiles), ImportDirs = new(dirs), UseReflection = false };
                spec.Body = new RequestBody { Mode = BodyMode.Raw, Language = RawLanguage.Json, Raw = ProtoCodec.Template(m.Input) };
                store.CreateRequest(collection, m.Name, spec);
                report.Requests++;
            }
        }
        if (set.Services.Count == 0) report.Warnings.Add("The files define no services.");
        return report;
    }
}

/// <summary>A grpcurl command for a gRPC request.</summary>
public static class Grpcurl
{
    public static string Generate(Uri address, IReadOnlyList<KeyValuePair<string, string>> metadata, string body, string service, string method,
        IReadOnlyList<string> protoFiles, IReadOnlyList<string> importDirs)
    {
        static string Q(string s) => "'" + s.Replace("'", "'\\''") + "'";
        var sb = new StringBuilder("grpcurl");
        if (address.Scheme == "http") sb.Append(" -plaintext");
        foreach (var d in importDirs) sb.Append(" -import-path ").Append(Q(d));
        foreach (var f in protoFiles) sb.Append(" -proto ").Append(Q(f));
        foreach (var (k, v) in metadata) sb.Append(" -H ").Append(Q($"{k}: {v}"));
        string compact;
        try { compact = body.Trim().Length == 0 ? "{}" : JsonNode.Parse(body)?.ToJsonString() ?? "{}"; }
        catch (JsonException) { compact = body; }
        sb.Append(" -d ").Append(Q(compact));
        sb.Append(' ').Append(address.Host.Contains(':') ? $"[{address.Host}]" : address.Host).Append(':').Append(address.Port);
        // Quoted like everything else: names come from a request file, which may not be the user's own.
        sb.Append(' ').Append(Q($"{service}/{method}"));
        return sb.ToString();
    }
}
