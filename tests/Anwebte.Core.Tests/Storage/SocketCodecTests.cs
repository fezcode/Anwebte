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
}
