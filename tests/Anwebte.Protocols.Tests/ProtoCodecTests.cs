using System.Text.Json.Nodes;
using Anwebte.Protocols.Grpc;
using Anwebte.Protocols.Tests.Shop;
using Google.Protobuf;
using Google.Protobuf.Reflection;

namespace Anwebte.Protocols.Tests;

public sealed class ProtoCodecTests
{
    static readonly string Protos = Path.Combine(AppContext.BaseDirectory, "Protos");
    static ProtoSet Shop() => ProtoSet.Load([Path.Combine(Protos, "shop", "catalog.proto")], [Protos]);

    const string Full = """
        {
          "d": 1.5, "f": 2.25, "i32": -7, "i64": "-9007199254740993", "u32": 4000000000, "u64": "18446744073709551615",
          "s32": -3, "s64": "-4", "fx32": 5, "fx64": "6", "sfx32": -8, "sfx64": "-9", "flag": true, "text": "héllo",
          "blob": "AAEC/w==", "tier": "TIER_GOLD", "price": { "currency": "EUR", "units": "12", "nanos": 500000000 },
          "numbers": [1, 2, 300], "words": ["a", "b"], "prices": [{ "currency": "USD" }, { "units": "1" }],
          "counts": { "x": 1, "y": 2 }, "byId": { "7": { "currency": "TRY" } }, "numberChoice": 42,
          "inner": { "note": "top", "children": [{ "note": "kid" }] },
          "at": "2026-12-18T10:20:30.123Z", "took": "1.500s", "maybeText": "", "maybeNumber": "5",
          "extra": { "k": [1, "two", true, null, { "n": 2.5 }] }, "anyValue": "v", "opt": 0, "tiers": ["TIER_SILVER", "TIER_GOLD"]
        }
        """;

    [Fact]
    public void Proto_Load_WithImports()
    {
        var set = Shop();
        var catalog = Assert.Single(set.Services, s => s.FullName == "shop.Catalog");
        Assert.Equal(["Echo", "GetItem", "ListItems", "AddItems", "Chat", "Fail"], catalog.Methods.Select(m => m.Name));
        var list = set.Method("shop.Catalog", "ListItems")!;
        Assert.Equal(("/shop.Catalog/ListItems", false, true), (list.Path, list.ClientStreaming, list.ServerStreaming));
        Assert.Equal((true, true), (set.Method("shop.Catalog", "Chat")!.ClientStreaming, set.Method("shop.Catalog", "Chat")!.ServerStreaming));
        Assert.Equal("shop.common.Money", set.Message("shop.common.Money").FullName);
    }

    [Fact]
    public void Proto_Load_SyntaxError_FileLine()
    {
        var dir = Path.Combine(Path.GetTempPath(), "anwebte-proto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "broken.proto");
            File.Copy(Path.Combine(Protos, "bad", "broken.txt"), file);
            var e = Assert.Throws<ProtoException>(() => ProtoSet.Load([file], [dir]));
            Assert.Contains("broken.proto", e.Message);
            Assert.Contains("broken.proto:7:", e.Message); // the token after the missing ";"
            var missing = Assert.Throws<ProtoException>(() => ProtoSet.Load([Path.Combine(dir, "nope.proto")], [dir]));
            Assert.Contains("nope.proto", missing.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ProtoCodec_RoundTrip_Shapes()
    {
        var set = Shop();
        var type = set.Message("shop.Shapes");
        var reference = JsonParser.Default.Parse<Shapes>(Full);
        var mine = ProtoCodec.Encode(type, Full);
        Assert.Equal(Convert.ToHexString(reference.ToByteArray()), Convert.ToHexString(mine));

        var decoded = JsonNode.Parse(ProtoCodec.Decode(type, reference.ToByteArray()))!;
        var expected = JsonNode.Parse(JsonFormatter.Default.Format(reference))!;
        Assert.True(JsonNode.DeepEquals(expected, decoded), $"expected {expected.ToJsonString()}\n     got {decoded.ToJsonString()}");

        // Unpacked repeated numbers (proto2 writers) decode too, and unknown fields are kept by number.
        var extra = new byte[] { 0x90, 0x01, 0x05, 0x90, 0x01, 0x06, 0xF8, 0x06, 0x09 }; // numbers=5, numbers=6 unpacked; field 111 varint 9
        var withExtra = JsonNode.Parse(ProtoCodec.Decode(type, extra))!.AsObject();
        Assert.Equal("[5,6]", withExtra["numbers"]!.ToJsonString());
        Assert.Equal("9", withExtra["111"]!.GetValue<string>());

        // Defaults are not written; oneof members and optional fields are, even at their default.
        Assert.Empty(ProtoCodec.Encode(type, """{ "i32": 0, "text": "", "tier": "TIER_UNSPECIFIED" }"""));
        Assert.Equal(Convert.ToHexString(new Shapes { Opt = 0, NameChoice = "" }.ToByteArray()), Convert.ToHexString(ProtoCodec.Encode(type, """{ "opt": 0, "nameChoice": "" }""")));
        // Proto field names are accepted as well as JSON names.
        Assert.Equal(ProtoCodec.Encode(type, """{ "maybeText": "x" }"""), ProtoCodec.Encode(type, """{ "maybe_text": "x" }"""));
    }

    [Theory]
    [InlineData("""{ "nope": 1 }""", "nope")]
    [InlineData("""{ "i32": "abc" }""", "i32")]
    [InlineData("""{ "price": { "units": [1] } }""", "price.units")]
    [InlineData("""{ "tier": "TIER_PLATINUM" }""", "tier")]
    [InlineData("""{ "numbers": [1, "x"] }""", "numbers[1]")]
    [InlineData("""{ "at": "yesterday" }""", "at")]
    [InlineData("""{ "i32": 3000000000 }""", "i32")]
    [InlineData("""[1]""", "shop.Shapes")]
    [InlineData("""{ "text": "a" """, "JSON")]
    public void ProtoCodec_BadJson_NamesTheField(string json, string field)
    {
        var type = Shop().Message("shop.Shapes");
        var e = Assert.Throws<ProtoException>(() => ProtoCodec.Encode(type, json));
        Assert.Contains(field, e.Message);
    }

    [Fact]
    public void ProtoCodec_Template()
    {
        var type = Shop().Message("shop.Shapes");
        var template = ProtoCodec.Template(type);
        var o = JsonNode.Parse(template)!.AsObject();
        Assert.Equal("TIER_UNSPECIFIED", o["tier"]!.GetValue<string>());
        Assert.Equal("", o["price"]!["currency"]!.GetValue<string>());
        Assert.Equal("0", o["i64"]!.GetValue<string>());
        Assert.NotNull(o["at"]);
        Assert.True(o["inner"]!["children"] is JsonArray);
        // A template always encodes.
        ProtoCodec.Encode(type, template);
    }

    [Fact]
    public void ProtoCodec_Any_Float_AndHostileShapes()
    {
        var type = Shop().Message("shop.Shapes");
        // Any holding one of the user's own types (resolved from the message's files, not any.proto's).
        const string json = """{ "detail": { "@type": "type.googleapis.com/shop.common.Money", "currency": "EUR", "units": "3" }, "f": 0.1 }""";
        var registry = TypeRegistry.FromMessages(Anwebte.Protocols.Tests.Shop.Common.Money.Descriptor);
        var reference = new JsonParser(JsonParser.Settings.Default.WithTypeRegistry(registry)).Parse<Shapes>(json);
        Assert.Equal(Convert.ToHexString(reference.ToByteArray()), Convert.ToHexString(ProtoCodec.Encode(type, json)));
        var decoded = JsonNode.Parse(ProtoCodec.Decode(type, reference.ToByteArray()))!;
        Assert.Equal("EUR", decoded["detail"]!["currency"]!.GetValue<string>());
        // A float shows as a float (0.1), not its widened double.
        Assert.Equal("0.1", decoded["f"]!.ToJsonString());

        // Deep (legal) nesting decodes; a Value with no kind is a ProtoException, not a crash.
        var deep = new Shapes.Types.Inner { Note = "0" };
        var cur = deep;
        for (var i = 1; i < 45; i++) { var next = new Shapes.Types.Inner { Note = i.ToString() }; cur.Children.Add(next); cur = next; }
        var deepJson = ProtoCodec.Decode(type, new Shapes { Inner = deep }.ToByteArray());
        Assert.Contains("\"44\"", deepJson);
        var emptyValue = new byte[] { 0xFA, 0x01, 0x00 }; // any_value (31) = Value{} with no kind
        Assert.Throws<ProtoException>(() => ProtoCodec.Decode(type, emptyValue));
    }
}
