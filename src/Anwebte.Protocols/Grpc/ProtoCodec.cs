using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;

namespace Anwebte.Protocols.Grpc;

/// <summary>
/// Protobuf messages without generated code: JSON (the proto3 JSON mapping) to wire bytes and back, driven by
/// descriptors. Fields go out in number order, repeated scalars packed, proto3 defaults skipped unless the field
/// tracks presence (optional, oneof), as Google's own serializers do, so the bytes match theirs.
/// </summary>
public static class ProtoCodec
{
    const int MaxDepth = 100;

    // The file the outermost message came from: Any's type is looked up there and in what it imports (not in any.proto).
    [ThreadStatic] static FileDescriptor? _root;

    static T WithRoot<T>(MessageDescriptor type, Func<T> work)
    {
        var outer = _root;
        _root ??= type.File;
        try { return work(); }
        finally { _root = outer; }
    }

    static readonly Dictionary<string, MessageDescriptor> WellKnownTypes = new MessageDescriptor[]
    {
        Timestamp.Descriptor, Duration.Descriptor, Struct.Descriptor, Value.Descriptor, ListValue.Descriptor, Empty.Descriptor,
        FieldMask.Descriptor, DoubleValue.Descriptor, FloatValue.Descriptor, Int64Value.Descriptor, UInt64Value.Descriptor,
        Int32Value.Descriptor, UInt32Value.Descriptor, BoolValue.Descriptor, StringValue.Descriptor, BytesValue.Descriptor,
    }.ToDictionary(d => d.FullName);

    // ---- encode -------------------------------------------------------------------------------------------------

    public static byte[] Encode(MessageDescriptor type, string json)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException e) { throw new ProtoException("The message is not valid JSON: " + e.Message, e); }
        if (node is not JsonObject && !WellKnownTypes.ContainsKey(type.FullName) && type.FullName != Any.Descriptor.FullName)
            throw new ProtoException($"A {type.FullName} message is written as a JSON object.");
        return WithRoot(type, () => EncodeValue(type, node, type.FullName, 0));
    }

    static byte[] EncodeValue(MessageDescriptor type, JsonNode? node, string path, int depth)
    {
        if (depth > MaxDepth) throw new ProtoException($"{path}: the message is nested too deeply.");
        if (WellKnownTypes.TryGetValue(type.FullName, out var known))
        {
            try { return JsonParser.Default.Parse(node?.ToJsonString() ?? "null", known).ToByteArray(); }
            catch (Exception e) when (e is InvalidProtocolBufferException or InvalidJsonException or FormatException or JsonException or InvalidOperationException)
            {
                throw new ProtoException($"{path}: {e.Message}", e);
            }
        }
        if (type.FullName == Any.Descriptor.FullName) return EncodeAny(type, node, path, depth);
        if (node is not JsonObject o) throw new ProtoException($"{path}: expected an object ({type.FullName}).");

        var values = new Dictionary<FieldDescriptor, JsonNode?>();
        foreach (var (key, value) in o)
        {
            var field = type.FindFieldByName(key) ?? type.Fields.InDeclarationOrder().FirstOrDefault(f => f.JsonName == key)
                ?? throw new ProtoException($"{Join(path, key)}: unknown field in {type.FullName}.");
            if (!values.TryAdd(field, value)) throw new ProtoException($"{Join(path, key)}: the field is given twice.");
        }
        foreach (var oneof in type.Oneofs.Where(x => !x.IsSynthetic))
        {
            var set = oneof.Fields.Where(f => values.TryGetValue(f, out var v) && v is not null).ToList();
            if (set.Count > 1) throw new ProtoException($"{Join(path, set[1].JsonName)}: only one of {string.Join(", ", oneof.Fields.Select(f => f.JsonName))} can be set.");
        }

        using var ms = new MemoryStream();
        var output = new CodedOutputStream(ms, leaveOpen: true);
        foreach (var field in type.Fields.InFieldNumberOrder())
        {
            if (!values.TryGetValue(field, out var value)) continue;
            var fieldPath = Join(path, field.JsonName);
            // null means "not set", except for google.protobuf.Value, where it is the null value.
            if (value is null && !(field.FieldType == FieldType.Message && field.MessageType.FullName == Value.Descriptor.FullName && !field.IsRepeated)) continue;
            WriteField(output, field, value, fieldPath, depth);
        }
        output.Flush();
        return ms.ToArray();
    }

    static void WriteField(CodedOutputStream output, FieldDescriptor field, JsonNode? value, string path, int depth)
    {
        if (field.IsMap)
        {
            if (value is not JsonObject map) throw new ProtoException($"{path}: expected an object (a map).");
            var keyField = field.MessageType.FindFieldByNumber(1);
            var valueField = field.MessageType.FindFieldByNumber(2);
            foreach (var (k, v) in map)
            {
                var entryPath = $"{path}[\"{k}\"]";
                using var entry = new MemoryStream();
                var e = new CodedOutputStream(entry, leaveOpen: true);
                var keyNode = keyField.FieldType == FieldType.Bool ? JsonValue.Create(k == "true" ? true : k == "false" ? false : throw new ProtoException($"{entryPath}: a bool key is true or false.")) : (JsonNode)JsonValue.Create(k);
                WriteSingle(e, keyField, keyNode, entryPath, depth, skipDefault: true);
                if (v is not null) WriteSingle(e, valueField, v, entryPath, depth, skipDefault: true);
                e.Flush();
                output.WriteTag(field.FieldNumber, WireFormat.WireType.LengthDelimited);
                output.WriteBytes(ByteString.CopyFrom(entry.ToArray()));
            }
            return;
        }
        if (field.IsRepeated)
        {
            if (value is not JsonArray items) throw new ProtoException($"{path}: expected an array.");
            if (field.IsPacked && IsPackable(field.FieldType))
            {
                if (items.Count == 0) return;
                using var packed = new MemoryStream();
                var p = new CodedOutputStream(packed, leaveOpen: true);
                for (var i = 0; i < items.Count; i++) WriteScalar(p, field, items[i], $"{path}[{i}]");
                p.Flush();
                output.WriteTag(field.FieldNumber, WireFormat.WireType.LengthDelimited);
                output.WriteBytes(ByteString.CopyFrom(packed.ToArray()));
                return;
            }
            for (var i = 0; i < items.Count; i++) WriteSingle(output, field, items[i], $"{path}[{i}]", depth, skipDefault: false);
            return;
        }
        WriteSingle(output, field, value, path, depth, skipDefault: !field.HasPresence);
    }

    static void WriteSingle(CodedOutputStream output, FieldDescriptor field, JsonNode? value, string path, int depth, bool skipDefault)
    {
        if (field.FieldType is FieldType.Message or FieldType.Group)
        {
            var bytes = EncodeValue(field.MessageType, value, path, depth + 1);
            output.WriteTag(field.FieldNumber, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(bytes));
            return;
        }
        if (skipDefault && IsDefault(field, value, path)) return;
        output.WriteTag(field.FieldNumber, WireTypeOf(field.FieldType));
        WriteScalar(output, field, value, path);
    }

    static bool IsDefault(FieldDescriptor field, JsonNode? value, string path) => field.FieldType switch
    {
        FieldType.String => Str(value, path).Length == 0,
        FieldType.Bytes => Bytes(value, path).Length == 0,
        FieldType.Bool => !Bool(value, path),
        FieldType.Enum => EnumNumber(field, value, path) == 0,
        FieldType.Double or FieldType.Float => Double(value, path) is var d && d == 0 && !double.IsNegative(d),
        FieldType.UInt64 or FieldType.Fixed64 => UInt64(value, path) == 0,
        FieldType.UInt32 or FieldType.Fixed32 => UInt32(value, path) == 0,
        FieldType.Int64 or FieldType.SInt64 or FieldType.SFixed64 => Int64(value, path) == 0,
        _ => Int32(value, path) == 0,
    };

    static void WriteScalar(CodedOutputStream o, FieldDescriptor field, JsonNode? v, string path)
    {
        switch (field.FieldType)
        {
            case FieldType.Double: o.WriteDouble(Double(v, path)); break;
            case FieldType.Float: o.WriteFloat((float)Double(v, path)); break;
            case FieldType.Int64: o.WriteInt64(Int64(v, path)); break;
            case FieldType.UInt64: o.WriteUInt64(UInt64(v, path)); break;
            case FieldType.Int32: o.WriteInt32(Int32(v, path)); break;
            case FieldType.Fixed64: o.WriteFixed64(UInt64(v, path)); break;
            case FieldType.Fixed32: o.WriteFixed32(UInt32(v, path)); break;
            case FieldType.Bool: o.WriteBool(Bool(v, path)); break;
            case FieldType.String: o.WriteString(Str(v, path)); break;
            case FieldType.Bytes: o.WriteBytes(ByteString.CopyFrom(Bytes(v, path))); break;
            case FieldType.UInt32: o.WriteUInt32(UInt32(v, path)); break;
            case FieldType.SFixed32: o.WriteSFixed32(Int32(v, path)); break;
            case FieldType.SFixed64: o.WriteSFixed64(Int64(v, path)); break;
            case FieldType.SInt32: o.WriteSInt32(Int32(v, path)); break;
            case FieldType.SInt64: o.WriteSInt64(Int64(v, path)); break;
            case FieldType.Enum: o.WriteEnum(EnumNumber(field, v, path)); break;
            default: throw new ProtoException($"{path}: {field.FieldType} fields are not supported.");
        }
    }

    static byte[] EncodeAny(MessageDescriptor anyType, JsonNode? node, string path, int depth)
    {
        if (node is null) return [];
        if (node is not JsonObject o) throw new ProtoException($"{path}: expected an object with \"@type\" (google.protobuf.Any).");
        if (o.Count == 0) return [];
        var url = o["@type"] is JsonValue t && t.TryGetValue<string>(out var s) ? s : throw new ProtoException($"{path}: an Any needs \"@type\".");
        var inner = Resolve(anyType, url[(url.LastIndexOf('/') + 1)..]) ?? throw new ProtoException($"{path}: the type {url} is not in the loaded files.");
        byte[] value;
        if (WellKnownTypes.ContainsKey(inner.FullName) || inner.FullName == Any.Descriptor.FullName) value = EncodeValue(inner, o["value"], Join(path, "value"), depth + 1);
        else
        {
            var rest = new JsonObject();
            foreach (var (k, v) in o) if (k != "@type") rest[k] = v?.DeepClone();
            value = EncodeValue(inner, rest, path, depth + 1);
        }
        return new Any { TypeUrl = url, Value = ByteString.CopyFrom(value) }.ToByteArray();
    }

    // ---- decode -------------------------------------------------------------------------------------------------

    /// <summary>The message as proto3 JSON (indented). Fields the descriptor does not know are kept under their number.</summary>
    public static string Decode(MessageDescriptor type, ReadOnlySpan<byte> wire)
    {
        var bytes = wire.ToArray();
        try
        {
            return WithRoot(type, () => DecodeValue(type, bytes, 0))?.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true, MaxDepth = 4 * MaxDepth + 8, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }) ?? "null";
        }
        catch (Exception e) when (e is InvalidOperationException or JsonException or ArgumentException or FormatException)
        {
            throw new ProtoException($"{type.FullName}: the message could not be shown as JSON ({e.Message}).", e);
        }
    }

    static JsonNode? DecodeValue(MessageDescriptor type, byte[] wire, int depth)
    {
        if (depth > MaxDepth) throw new ProtoException($"{type.FullName}: the message is nested too deeply.");
        try
        {
            if (WellKnownTypes.TryGetValue(type.FullName, out var known))
                return JsonNode.Parse(JsonFormatter.Default.Format(known.Parser.ParseFrom(wire)));
            if (type.FullName == Any.Descriptor.FullName) return DecodeAny(type, wire, depth);
            return DecodeMessage(type, wire, depth);
        }
        catch (InvalidProtocolBufferException e) { throw new ProtoException($"{type.FullName}: the bytes are not a valid message ({e.Message}).", e); }
        catch (Exception e) when (e is InvalidOperationException or JsonException)
        {
            // Google's formatter refuses some well-known values (a Value with no kind); that is a bad message, not a crash.
            throw new ProtoException($"{type.FullName}: {e.Message}", e);
        }
    }

    static JsonObject DecodeMessage(MessageDescriptor type, byte[] wire, int depth)
    {
        var input = new CodedInputStream(wire);
        var singles = new Dictionary<FieldDescriptor, JsonNode?>();
        var lists = new Dictionary<FieldDescriptor, JsonArray>();
        var maps = new Dictionary<FieldDescriptor, JsonObject>();
        var unknown = new JsonObject();
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            var number = WireFormat.GetTagFieldNumber(tag);
            var wireType = WireFormat.GetTagWireType(tag);
            var field = type.FindFieldByNumber(number);
            if (field is null || (wireType != WireTypeOf(field.FieldType) && !(field.IsRepeated && wireType == WireFormat.WireType.LengthDelimited && IsPackable(field.FieldType))))
            {
                JsonNode? raw = wireType switch
                {
                    WireFormat.WireType.Varint => JsonValue.Create(input.ReadUInt64().ToString(CultureInfo.InvariantCulture)),
                    WireFormat.WireType.Fixed64 => JsonValue.Create(input.ReadFixed64().ToString(CultureInfo.InvariantCulture)),
                    WireFormat.WireType.Fixed32 => JsonValue.Create(input.ReadFixed32().ToString(CultureInfo.InvariantCulture)),
                    WireFormat.WireType.LengthDelimited => JsonValue.Create(Convert.ToBase64String(input.ReadBytes().ToByteArray())),
                    _ => null,
                };
                if (raw is null) input.SkipLastField();
                else unknown[number.ToString(CultureInfo.InvariantCulture)] = raw;
                continue;
            }
            if (field.IsMap)
            {
                var (k, v) = DecodeEntry(field, input.ReadBytes().ToByteArray(), depth);
                if (!maps.TryGetValue(field, out var m)) maps[field] = m = new JsonObject();
                m[k] = v;
            }
            else if (field.IsRepeated)
            {
                if (!lists.TryGetValue(field, out var list)) lists[field] = list = new JsonArray();
                if (wireType == WireFormat.WireType.LengthDelimited && IsPackable(field.FieldType))
                {
                    var packed = new CodedInputStream(input.ReadBytes().ToByteArray());
                    while (!packed.IsAtEnd) list.Add(ReadScalar(packed, field));
                }
                else list.Add(ReadOne(input, field, depth));
            }
            else singles[field] = ReadOne(input, field, depth);
        }

        var result = new JsonObject();
        foreach (var field in type.Fields.InFieldNumberOrder())
        {
            if (maps.TryGetValue(field, out var m)) result[field.JsonName] = m;
            else if (lists.TryGetValue(field, out var l)) result[field.JsonName] = l;
            else if (singles.TryGetValue(field, out var v))
            {
                // As Google's formatter: a field without presence at its default value is left out.
                if (!field.HasPresence && field.FieldType is not (FieldType.Message or FieldType.Group) && IsDefaultNode(field, v)) continue;
                result[field.JsonName] = v;
            }
        }
        foreach (var (k, v) in unknown.ToList()) { unknown.Remove(k); result[k] = v; }
        return result;
    }

    static (string Key, JsonNode? Value) DecodeEntry(FieldDescriptor mapField, byte[] wire, int depth)
    {
        var keyField = mapField.MessageType.FindFieldByNumber(1);
        var valueField = mapField.MessageType.FindFieldByNumber(2);
        JsonNode? key = null, value = null;
        var input = new CodedInputStream(wire);
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            var n = WireFormat.GetTagFieldNumber(tag);
            if (n == 1) key = ReadOne(input, keyField, depth);
            else if (n == 2) value = ReadOne(input, valueField, depth);
            else input.SkipLastField();
        }
        key ??= DefaultNode(keyField);
        value ??= valueField.FieldType == FieldType.Message ? DecodeValue(valueField.MessageType, [], depth + 1) : DefaultNode(valueField);
        var keyText = key is JsonValue kv && kv.TryGetValue<bool>(out var b) ? (b ? "true" : "false") : key!.GetValue<object>().ToString()!;
        return (keyText, value);
    }

    static JsonNode? ReadOne(CodedInputStream input, FieldDescriptor field, int depth) =>
        field.FieldType is FieldType.Message or FieldType.Group
            ? DecodeValue(field.MessageType, input.ReadBytes().ToByteArray(), depth + 1)
            : ReadScalar(input, field);

    static JsonNode? ReadScalar(CodedInputStream i, FieldDescriptor field) => field.FieldType switch
    {
        FieldType.Double => DoubleNode(i.ReadDouble()),
        FieldType.Float => FloatNode(i.ReadFloat()),
        FieldType.Int64 => JsonValue.Create(i.ReadInt64().ToString(CultureInfo.InvariantCulture)),
        FieldType.UInt64 => JsonValue.Create(i.ReadUInt64().ToString(CultureInfo.InvariantCulture)),
        FieldType.Int32 => JsonValue.Create(i.ReadInt32()),
        FieldType.Fixed64 => JsonValue.Create(i.ReadFixed64().ToString(CultureInfo.InvariantCulture)),
        FieldType.Fixed32 => JsonValue.Create(i.ReadFixed32()),
        FieldType.Bool => JsonValue.Create(i.ReadBool()),
        FieldType.String => JsonValue.Create(i.ReadString()),
        FieldType.Bytes => JsonValue.Create(Convert.ToBase64String(i.ReadBytes().ToByteArray())),
        FieldType.UInt32 => JsonValue.Create(i.ReadUInt32()),
        FieldType.SFixed32 => JsonValue.Create(i.ReadSFixed32()),
        FieldType.SFixed64 => JsonValue.Create(i.ReadSFixed64().ToString(CultureInfo.InvariantCulture)),
        FieldType.SInt32 => JsonValue.Create(i.ReadSInt32()),
        FieldType.SInt64 => JsonValue.Create(i.ReadSInt64().ToString(CultureInfo.InvariantCulture)),
        FieldType.Enum => EnumNode(field.EnumType, i.ReadEnum()),
        _ => throw new ProtoException($"{field.FullName}: {field.FieldType} fields are not supported."),
    };

    static JsonNode DoubleNode(double d) =>
        double.IsNaN(d) ? JsonValue.Create("NaN") : double.IsPositiveInfinity(d) ? JsonValue.Create("Infinity") : double.IsNegativeInfinity(d) ? JsonValue.Create("-Infinity") : JsonValue.Create(d);

    // A float is written with float precision (0.1, not 0.10000000149011612), as Google's formatter does.
    static JsonNode FloatNode(float f) =>
        float.IsFinite(f) ? JsonNode.Parse(f.ToString("R", CultureInfo.InvariantCulture))! : DoubleNode(f);

    static JsonNode EnumNode(EnumDescriptor e, int n) => e.FindValueByNumber(n) is { } v ? JsonValue.Create(v.Name) : JsonValue.Create(n);

    static JsonNode? DecodeAny(MessageDescriptor anyType, byte[] wire, int depth)
    {
        var any = Any.Parser.ParseFrom(wire);
        if (any.TypeUrl.Length == 0) return new JsonObject();
        var inner = Resolve(anyType, any.TypeUrl[(any.TypeUrl.LastIndexOf('/') + 1)..]);
        if (inner is null) return new JsonObject { ["@type"] = any.TypeUrl, ["value"] = Convert.ToBase64String(any.Value.ToByteArray()) };
        var decoded = DecodeValue(inner, any.Value.ToByteArray(), depth + 1);
        if (WellKnownTypes.ContainsKey(inner.FullName) || inner.FullName == Any.Descriptor.FullName || decoded is not JsonObject fields)
            return new JsonObject { ["@type"] = any.TypeUrl, ["value"] = decoded };
        var result = new JsonObject { ["@type"] = any.TypeUrl };
        foreach (var (k, v) in fields.ToList()) { fields.Remove(k); result[k] = v; }
        return result;
    }

    /// <summary>Finds a message type by full name in the file of <paramref name="from"/> and everything it imports.</summary>
    static MessageDescriptor? Resolve(MessageDescriptor from, string fullName)
    {
        var seen = new HashSet<string>();
        var queue = new Queue<FileDescriptor>(_root is { } root ? [root, from.File] : [from.File]);
        while (queue.Count > 0)
        {
            var f = queue.Dequeue();
            if (!seen.Add(f.Name)) continue;
            // FindTypeByName takes names relative to the file's package; full names are matched here, nested types included.
            if (Find(f.MessageTypes, fullName) is { } m) return m;
            foreach (var d in f.Dependencies) queue.Enqueue(d);
        }
        return WellKnownTypes.GetValueOrDefault(fullName);
    }

    static MessageDescriptor? Find(IEnumerable<MessageDescriptor> types, string fullName)
    {
        foreach (var t in types)
        {
            if (t.FullName == fullName) return t;
            if (fullName.StartsWith(t.FullName + ".", StringComparison.Ordinal) && Find(t.NestedTypes, fullName) is { } nested) return nested;
        }
        return null;
    }

    // ---- template -----------------------------------------------------------------------------------------------

    /// <summary>A sample body for the editor: every field at an example value (the first member of each oneof).</summary>
    public static string Template(MessageDescriptor type) =>
        TemplateValue(type, 0).ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    static JsonNode? TemplateValue(MessageDescriptor type, int depth)
    {
        switch (type.FullName)
        {
            case "google.protobuf.Timestamp": return JsonValue.Create("1970-01-01T00:00:00Z");
            case "google.protobuf.Duration": return JsonValue.Create("0s");
            case "google.protobuf.Struct": case "google.protobuf.Empty": case "google.protobuf.Any": return new JsonObject();
            case "google.protobuf.Value": return null;
            case "google.protobuf.ListValue": return new JsonArray();
            case "google.protobuf.FieldMask": return JsonValue.Create("");
        }
        if (WellKnownTypes.ContainsKey(type.FullName)) return TemplateField(type.FindFieldByNumber(1), depth);
        var o = new JsonObject();
        if (depth > 3) return o;
        var oneofsSeen = new HashSet<OneofDescriptor>();
        foreach (var f in type.Fields.InDeclarationOrder())
        {
            if (f.RealContainingOneof is { } oneof && !oneofsSeen.Add(oneof)) continue;
            if (f.IsMap)
            {
                var keyField = f.MessageType.FindFieldByNumber(1);
                var key = keyField.FieldType == FieldType.String ? "key" : keyField.FieldType == FieldType.Bool ? "true" : "0";
                o[f.JsonName] = depth >= 3 ? new JsonObject() : new JsonObject { [key] = TemplateField(f.MessageType.FindFieldByNumber(2), depth + 1) };
            }
            else if (f.IsRepeated) o[f.JsonName] = depth >= 3 ? new JsonArray() : new JsonArray(TemplateField(f, depth + 1));
            else o[f.JsonName] = TemplateField(f, depth + 1);
        }
        return o;
    }

    static JsonNode? TemplateField(FieldDescriptor f, int depth) => f.FieldType switch
    {
        FieldType.Message or FieldType.Group => TemplateValue(f.MessageType, depth),
        FieldType.String => JsonValue.Create(""),
        FieldType.Bytes => JsonValue.Create(""),
        FieldType.Bool => JsonValue.Create(false),
        FieldType.Enum => JsonValue.Create(f.EnumType.Values.FirstOrDefault()?.Name ?? "0"),
        FieldType.Int64 or FieldType.UInt64 or FieldType.Fixed64 or FieldType.SFixed64 or FieldType.SInt64 => JsonValue.Create("0"),
        FieldType.Double or FieldType.Float => JsonValue.Create(0.0),
        _ => JsonValue.Create(0),
    };

    // ---- values -------------------------------------------------------------------------------------------------

    /// <summary>Error paths start at the message's full name: <c>shop.Shapes.price.units</c>, <c>shop.Shapes.numbers[1]</c>.</summary>
    static string Join(string path, string name) => path.Length == 0 ? name : path + "." + name;

    static bool IsPackable(FieldType t) => t is not (FieldType.String or FieldType.Bytes or FieldType.Message or FieldType.Group);

    static WireFormat.WireType WireTypeOf(FieldType t) => t switch
    {
        FieldType.Double or FieldType.Fixed64 or FieldType.SFixed64 => WireFormat.WireType.Fixed64,
        FieldType.Float or FieldType.Fixed32 or FieldType.SFixed32 => WireFormat.WireType.Fixed32,
        FieldType.String or FieldType.Bytes or FieldType.Message => WireFormat.WireType.LengthDelimited,
        FieldType.Group => WireFormat.WireType.StartGroup,
        _ => WireFormat.WireType.Varint,
    };

    static JsonNode DefaultNode(FieldDescriptor f) => f.FieldType switch
    {
        FieldType.String => JsonValue.Create(""),
        FieldType.Bytes => JsonValue.Create(""),
        FieldType.Bool => JsonValue.Create(false),
        FieldType.Enum => EnumNode(f.EnumType, 0),
        FieldType.Int64 or FieldType.UInt64 or FieldType.Fixed64 or FieldType.SFixed64 or FieldType.SInt64 => JsonValue.Create("0"),
        FieldType.Double or FieldType.Float => JsonValue.Create(0.0),
        _ => JsonValue.Create(0),
    };

    static bool IsDefaultNode(FieldDescriptor f, JsonNode? v) => v is null || v.ToJsonString() == DefaultNode(f).ToJsonString()
        || (f.FieldType is FieldType.Double or FieldType.Float && v is JsonValue d && d.TryGetValue<double>(out var x) && x == 0 && !double.IsNegative(x));

    static JsonElement Element(JsonNode? v, string path, string expected) =>
        v is JsonValue jv && jv.TryGetValue<JsonElement>(out var e) ? e
        : v is JsonValue other ? JsonSerializer.SerializeToElement(other)
        : throw new ProtoException($"{path}: expected {expected}.");

    static string Str(JsonNode? v, string path)
    {
        var e = Element(v, path, "a string");
        return e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new ProtoException($"{path}: expected a string.");
    }

    static bool Bool(JsonNode? v, string path)
    {
        var e = Element(v, path, "true or false");
        return e.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new ProtoException($"{path}: expected true or false.") };
    }

    static byte[] Bytes(JsonNode? v, string path)
    {
        var s = Str(v, path).Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        try { return Convert.FromBase64String(s); }
        catch (FormatException) { throw new ProtoException($"{path}: expected base64 bytes."); }
    }

    static double Double(JsonNode? v, string path)
    {
        var e = Element(v, path, "a number");
        if (e.ValueKind == JsonValueKind.Number) return e.GetDouble();
        if (e.ValueKind == JsonValueKind.String)
        {
            var s = e.GetString()!;
            if (s == "NaN") return double.NaN;
            if (s == "Infinity") return double.PositiveInfinity;
            if (s == "-Infinity") return double.NegativeInfinity;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        }
        throw new ProtoException($"{path}: expected a number.");
    }

    static decimal Integer(JsonNode? v, string path, decimal min, decimal max)
    {
        var e = Element(v, path, "an integer");
        decimal value;
        if (e.ValueKind == JsonValueKind.Number && e.TryGetDecimal(out var dec)) value = dec;
        else if (e.ValueKind == JsonValueKind.String && decimal.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) value = parsed;
        else throw new ProtoException($"{path}: expected an integer.");
        if (value != decimal.Truncate(value)) throw new ProtoException($"{path}: expected an integer, not {value.ToString(CultureInfo.InvariantCulture)}.");
        if (value < min || value > max) throw new ProtoException($"{path}: {value.ToString(CultureInfo.InvariantCulture)} is out of range ({min} to {max}).");
        return value;
    }

    static int Int32(JsonNode? v, string path) => (int)Integer(v, path, int.MinValue, int.MaxValue);
    static uint UInt32(JsonNode? v, string path) => (uint)Integer(v, path, 0, uint.MaxValue);
    static long Int64(JsonNode? v, string path) => (long)Integer(v, path, long.MinValue, long.MaxValue);
    static ulong UInt64(JsonNode? v, string path) => (ulong)Integer(v, path, 0, ulong.MaxValue);

    static int EnumNumber(FieldDescriptor field, JsonNode? v, string path)
    {
        var e = Element(v, path, "an enum name or number");
        if (e.ValueKind == JsonValueKind.String)
            return field.EnumType.FindValueByName(e.GetString()!)?.Number
                ?? throw new ProtoException($"{path}: {e.GetString()} is not a value of {field.EnumType.FullName} ({string.Join(", ", field.EnumType.Values.Take(8).Select(x => x.Name))}).");
        return Int32(v, path);
    }
}
