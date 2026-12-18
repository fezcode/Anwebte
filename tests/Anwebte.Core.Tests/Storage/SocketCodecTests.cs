using Anwebte.Core.Model;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Storage;

public class SocketCodecTests
{
    [Fact]
    public void Codec_WebSocket_RoundTrip()
    {
        var spec = new RequestSpec { Name = "Chat", Kind = RequestKinds.WebSocket, Url = "wss://chat.example/ws" };
        spec.Socket.Subprotocols.AddRange(["chat.v2"]);
        spec.Socket.Events.AddRange(["message", "typing"]);
        spec.Socket.Messages.Add(new SavedMessage("Join", "{\n  \"room\": \"general\"  \n}"));
        spec.Socket.Messages.Add(new SavedMessage("Ping", "AQI=", "binary"));
        spec.Socket.Messages.Add(new SavedMessage("Say", "[\"hi\"]", "text", "chat"));
        spec.Socket.StopAfterMessages = 5;
        spec.Socket.TimeoutMs = 3000;
        var back = RequestFileCodec.Read(RequestFileCodec.Write(spec, "chat").Text, _ => null);
        Assert.Equal(RequestKinds.WebSocket, back.Kind);
        Assert.Equal(["chat.v2"], back.Socket.Subprotocols);
        Assert.Equal(["message", "typing"], back.Socket.Events);
        Assert.Equal(spec.Socket.Messages, back.Socket.Messages);
        Assert.Equal((5, 3000), (back.Socket.StopAfterMessages, back.Socket.TimeoutMs));
        var clone = spec.Clone();
        clone.Socket.Messages.Clear();
        Assert.Equal(3, spec.Socket.Messages.Count);

        var http = RequestFileCodec.Read(RequestFileCodec.Write(new RequestSpec { Url = "https://x" }, "x").Text, _ => null);
        Assert.Equal(RequestKinds.Http, http.Kind);
        Assert.DoesNotContain("(kind)", RequestFileCodec.Write(new RequestSpec { Url = "https://x" }, "x").Text);
    }

    [Fact]
    public void Codec_Grpc_RoundTrip()
    {
        var spec = new RequestSpec { Name = "Get item", Kind = RequestKinds.Grpc, Url = "grpc://localhost:5001" };
        spec.Grpc.Service = "shop.Catalog";
        spec.Grpc.Method = "GetItem";
        spec.Grpc.ProtoFiles.AddRange(["protos/shop/catalog.proto"]);
        spec.Grpc.ImportDirs.AddRange(["protos"]);
        spec.Grpc.UseReflection = false;
        spec.Grpc.DeadlineMs = 2500;
        var text = RequestFileCodec.Write(spec, "get-item").Text;
        var back = RequestFileCodec.Read(text, _ => null);
        Assert.Equal(RequestKinds.Grpc, back.Kind);
        Assert.Equal(("shop.Catalog", "GetItem", false, 2500), (back.Grpc.Service, back.Grpc.Method, back.Grpc.UseReflection, back.Grpc.DeadlineMs));
        Assert.Equal(["protos/shop/catalog.proto"], back.Grpc.ProtoFiles);
        Assert.Equal(["protos"], back.Grpc.ImportDirs);
        Assert.Equal("gRPC", RequestKinds.Tag(RequestKinds.Grpc, "POST"));
        Assert.True(RequestKinds.IsStreaming(RequestKinds.Grpc) == false);
        // Reflection is the default and is not written.
        Assert.True(RequestFileCodec.Read(RequestFileCodec.Write(new RequestSpec { Kind = RequestKinds.Grpc, Url = "grpc://x" }, "x").Text, _ => null).Grpc.UseReflection);
        var clone = spec.Clone();
        clone.Grpc.ProtoFiles.Clear();
        Assert.Single(spec.Grpc.ProtoFiles);
    }
}
