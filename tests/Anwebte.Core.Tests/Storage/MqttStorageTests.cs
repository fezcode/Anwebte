using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;

namespace Anwebte.Core.Tests.Storage;

public class MqttStorageTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly SecretVault _vault;

    public MqttStorageTests() => _vault = SecretVault.Load(_dir.File("vault.bin"), new FakeProtector());
    public void Dispose() => _dir.Dispose();

    string Root => Path.Combine(_dir.Path, "ws");

    (Workspace ws, WorkspaceStore store) NewWorkspace()
    {
        var ws = WorkspaceStore.Create(Root, "W");
        return (ws, new WorkspaceStore(ws, _vault));
    }

    [Fact]
    public void Mqtt_PasswordInVault_NotInFile()
    {
        var (_, store) = NewWorkspace();
        var coll = store.CreateCollection("Iot");
        var spec = new RequestSpec { Kind = RequestKinds.Mqtt, Url = "mqtts://broker.example:8883" };
        spec.Auth.Type = "basic";
        spec.Auth.Fields["username"] = "ada";
        spec.Auth.Fields["password"] = "s3cr3t-mq";
        spec.Mqtt.ClientId = "lamp-1";
        spec.Mqtt.Version = "3.1.1";
        spec.Mqtt.CleanStart = false;
        spec.Mqtt.KeepAliveSeconds = 30;
        spec.Mqtt.Qos = 1;
        spec.Mqtt.Retain = true;
        spec.Mqtt.Subscriptions.AddRange([new MqttSubscription("home/#", 1), new MqttSubscription("alerts")]);
        spec.Mqtt.WillTopic = "home/lamp/status";
        spec.Mqtt.WillPayload = "offline";
        spec.Mqtt.WillRetain = true;
        spec.Socket.Messages.Add(new SavedMessage("On", "{\"on\":true}", "text", "home/lamp/set"));
        var r = store.CreateRequest(coll, "Lamp", spec);
        var file = File.ReadAllText(store.FileOf(r));
        Assert.DoesNotContain("s3cr3t-mq", file);
        Assert.Contains("(kind) mqtt", file);
        var back = WorkspaceStore.Open(Root).Collections[0].Children.OfType<RequestItem>().Single().Spec;
        Assert.Equal(("lamp-1", "3.1.1", false, 30, 1, true), (back.Mqtt.ClientId, back.Mqtt.Version, back.Mqtt.CleanStart, back.Mqtt.KeepAliveSeconds, back.Mqtt.Qos, back.Mqtt.Retain));
        Assert.Equal([new MqttSubscription("home/#", 1), new MqttSubscription("alerts")], back.Mqtt.Subscriptions);
        Assert.Equal(("home/lamp/status", "offline", true), (back.Mqtt.WillTopic, back.Mqtt.WillPayload, back.Mqtt.WillRetain));
        Assert.Equal("home/lamp/set", back.Socket.Messages.Single().Event);
        Assert.Equal("s3cr3t-mq", _vault.Get(SecretKeys.Auth(r.RelativePath, "password")));
        Assert.Equal("MQTT", RequestKinds.Tag(RequestKinds.Mqtt, "GET"));
        Assert.True(RequestKinds.IsStreaming(RequestKinds.Mqtt));
    }
}
