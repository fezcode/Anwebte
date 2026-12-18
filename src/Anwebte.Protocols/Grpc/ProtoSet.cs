extern alias pbnet;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using PbSet = pbnet::Google.Protobuf.Reflection.FileDescriptorSet;

namespace Anwebte.Protocols.Grpc;

/// <summary>A .proto file that cannot be read, a message that does not fit its type, or a type that is not known.</summary>
public sealed class ProtoException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record GrpcMethod(string Service, string Name, MessageDescriptor Input, MessageDescriptor Output, bool ClientStreaming, bool ServerStreaming)
{
    public string Path => $"/{Service}/{Name}";
    public string Kind => (ClientStreaming, ServerStreaming) switch { (false, false) => "unary", (false, true) => "server streaming", (true, false) => "client streaming", _ => "bidirectional" };
}

public sealed record GrpcService(string FullName, IReadOnlyList<GrpcMethod> Methods);

/// <summary>
/// Services, methods and message types described at run time, from .proto files (parsed in-process, no protoc) or from
/// server reflection. There is no generated code: <see cref="ProtoCodec"/> turns JSON into wire bytes with these.
/// </summary>
public sealed partial class ProtoSet
{
    readonly Dictionary<string, MessageDescriptor> _messages = new(StringComparer.Ordinal);

    public IReadOnlyList<GrpcService> Services { get; }
    public IReadOnlyList<FileDescriptor> Files { get; }

    ProtoSet(IReadOnlyList<FileDescriptor> files)
    {
        Files = files;
        void AddMessages(IEnumerable<MessageDescriptor> ms)
        {
            foreach (var m in ms) { _messages[m.FullName] = m; AddMessages(m.NestedTypes); }
        }
        foreach (var f in files) AddMessages(f.MessageTypes);
        Services = files.SelectMany(f => f.Services).Select(s => new GrpcService(s.FullName,
            s.Methods.Select(m => new GrpcMethod(s.FullName, m.Name, m.InputType, m.OutputType, m.IsClientStreaming, m.IsServerStreaming)).ToList())).ToList();
    }

    public MessageDescriptor Message(string fullName) =>
        _messages.TryGetValue(fullName.TrimStart('.'), out var m) ? m : throw new ProtoException($"The message type {fullName} is not in the loaded files.");

    public MessageDescriptor? FindMessage(string fullName) => _messages.GetValueOrDefault(fullName.TrimStart('.'));

    public GrpcMethod? Method(string service, string method) =>
        Services.FirstOrDefault(s => s.FullName == service)?.Methods.FirstOrDefault(m => m.Name == method);

    /// <summary>Parses .proto files; imports resolve from <paramref name="importDirs"/> (and the well-known types).</summary>
    public static ProtoSet Load(IReadOnlyList<string> files, IReadOnlyList<string> importDirs, bool guarded = false)
    {
        var set = new PbSet();
        if (guarded)
        {
            // Reads stay inside the import folders and the listed files' folders: no ../ escapes, no network paths, .proto only.
            var roots = importDirs.Concat(files.Select(f => Path.GetDirectoryName(Path.GetFullPath(f))!))
                .Select(d => Path.GetFullPath(d).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).Distinct().ToList();
            set.FileSystem = new GuardedFileSystem(roots);
            foreach (var f in files)
            {
                if (!File.Exists(f)) continue;
                foreach (System.Text.RegularExpressions.Match m in ImportLine().Matches(File.ReadAllText(f)))
                {
                    var name = m.Groups[1].Value;
                    if (Path.IsPathRooted(name) || name.Replace('\\', '/').Split('/').Contains(".."))
                        throw new ProtoException($"{Path.GetFileName(f)} imports {name}, outside the folders it may read.");
                }
            }
        }
        foreach (var d in importDirs) set.AddImportPath(Path.GetFullPath(d));
        foreach (var f in files)
        {
            var full = Path.GetFullPath(f);
            if (!File.Exists(full)) throw new ProtoException($"{f} was not found.");
            // Named relative to an import folder when inside one, so imports of it match.
            var root = importDirs.Select(d => Path.GetFullPath(d).TrimEnd('\\', '/') + Path.DirectorySeparatorChar)
                .FirstOrDefault(d => full.StartsWith(d, StringComparison.OrdinalIgnoreCase));
            if (root is null) { set.AddImportPath(Path.GetDirectoryName(full)!); root = Path.GetDirectoryName(full)! + Path.DirectorySeparatorChar; }
            var name = full[root.Length..].Replace('\\', '/');
            if (!set.Add(name, true)) throw new ProtoException($"{f} could not be read.");
        }
        try { set.Process(); }
        catch (ArgumentException e) { throw new ProtoException("The .proto files could not be read: " + e.Message, e); }
        var errors = set.GetErrors().Where(e => e.IsError).ToList();
        if (errors.Count > 0)
            throw new ProtoException(string.Join(Environment.NewLine, errors.Take(10).Select(e => $"{e.File}:{e.LineNumber}:{e.ColumnNumber}: {e.Message}")));
        using var ms = new MemoryStream();
        set.Serialize(pbnet::ProtoBuf.Meta.RuntimeTypeModel.Default, ms, includeImports: true);
        return FromDescriptorSet(Google.Protobuf.Reflection.FileDescriptorSet.Parser.ParseFrom(ms.ToArray()).File);
    }

    /// <summary>Builds from file descriptors (server reflection gives these), adding well-known types they import.</summary>
    public static ProtoSet FromDescriptorSet(IEnumerable<FileDescriptorProto> protos)
    {
        var byName = new Dictionary<string, FileDescriptorProto>(StringComparer.Ordinal);
        foreach (var p in protos) byName.TryAdd(p.Name, p);
        foreach (var wk in WellKnown)
            if (!byName.ContainsKey(wk.Name)) byName[wk.Name] = FileDescriptorProto.Parser.ParseFrom(wk.SerializedData);
        // Dependencies first.
        var ordered = new List<FileDescriptorProto>();
        var state = new Dictionary<string, int>();
        void Visit(string name)
        {
            if (!byName.TryGetValue(name, out var p)) throw new ProtoException($"The import {name} is missing.");
            if (state.TryGetValue(name, out var st)) { if (st == 1) throw new ProtoException($"{name} imports itself."); return; }
            state[name] = 1;
            foreach (var d in p.Dependency) Visit(d);
            state[name] = 2;
            ordered.Add(p);
        }
        foreach (var n in byName.Keys.ToList()) Visit(n);
        try { return new ProtoSet(FileDescriptor.BuildFromByteStrings(ordered.Select(p => p.ToByteString()))); }
        catch (Exception e) when (e is DescriptorValidationException or ArgumentException or InvalidOperationException)
        {
            throw new ProtoException("The descriptors do not fit together: " + e.Message, e);
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:^|;)\s*import\s+(?:public\s+|weak\s+)?""([^""]+)""", System.Text.RegularExpressions.RegexOptions.Multiline)]
    private static partial System.Text.RegularExpressions.Regex ImportLine();

    sealed class GuardedFileSystem(List<string> roots) : pbnet::Google.Protobuf.Reflection.IFileSystem
    {
        bool May(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return false;
            var full = Path.GetFullPath(path);
            return !full.StartsWith(@"\\", StringComparison.Ordinal) && full.EndsWith(".proto", StringComparison.OrdinalIgnoreCase)
                && roots.Any(r => full.StartsWith(r, StringComparison.OrdinalIgnoreCase));
        }

        public bool Exists(string path) => May(path) && File.Exists(path);
        public TextReader OpenText(string path) => May(path) ? File.OpenText(path) : throw new FileNotFoundException(path);
    }

    static readonly FileDescriptor[] WellKnown =
    [
        Google.Protobuf.WellKnownTypes.AnyReflection.Descriptor, Google.Protobuf.WellKnownTypes.ApiReflection.Descriptor,
        Google.Protobuf.WellKnownTypes.DurationReflection.Descriptor, Google.Protobuf.WellKnownTypes.EmptyReflection.Descriptor,
        Google.Protobuf.WellKnownTypes.FieldMaskReflection.Descriptor, Google.Protobuf.WellKnownTypes.SourceContextReflection.Descriptor,
        Google.Protobuf.WellKnownTypes.StructReflection.Descriptor, Google.Protobuf.WellKnownTypes.TimestampReflection.Descriptor,
        Google.Protobuf.WellKnownTypes.TypeReflection.Descriptor, Google.Protobuf.WellKnownTypes.WrappersReflection.Descriptor,
    ];
}
