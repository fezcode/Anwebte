using Anwebte.App.ViewModels;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Protocols.Tests;

namespace Anwebte.App.Tests;

public class MqttUiTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    static async Task Until(Func<bool> c, Func<string> describe, int ms = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!c()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(describe()); await Task.Delay(20); }
    }

    [Fact]
    public async Task MqttTab_ConnectSubscribe()
    {
        await using var broker = await MqttBroker.StartAsync();
        broker.RequireAuth = true;
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        using var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var c = s.Store.CreateCollection("Home");
        // Credentials come from Basic auth, inherited from the collection; the password stays in the vault.
        c.Auth.Type = "basic";
        c.Auth.Fields["username"] = "ada";
        c.Auth.Fields["password"] = "pw";
        s.Store.SaveFolder(c);
        var r = s.Store.CreateRequest(c, "Lamp", new RequestSpec { Kind = RequestKinds.Mqtt, Url = $"mqtt://127.0.0.1:{broker.Port}" });
        using var tab = new RequestTabViewModel(s, r);
        Assert.True(tab.IsMqtt);
        Assert.True(tab.IsStreaming);
        Assert.Equal("MQTT", tab.TabTag);
        tab.MqttSubscriptionsText = "lamp/# 1\nalerts";
        tab.MqttQos = 1;
        await tab.Socket.ConnectAsync();
        string Describe() => tab.Socket.Status + " | " + string.Join(" | ", tab.Socket.Messages.Select(m => m.Direction + ":" + m.Type + ":" + m.Message.Event + ":" + m.Data));
        Assert.True(tab.Socket.IsConnected, Describe());
        await Until(() => tab.Socket.Messages.Count(m => m.Data.Contains("Subscribed")) == 2, Describe);
        tab.Socket.Composer = "on";
        tab.Socket.ComposerEvent = "lamp/1";
        await tab.Socket.SendAsync();
        await Until(() => tab.Socket.Messages.Any(m => m.Direction == "in" && m.Message.Event == "lamp/1" && m.Data == "on"), Describe);
        Assert.Contains(tab.Socket.Messages, m => m.Direction == "in" && m.Type.Contains("qos1"));
        tab.Socket.SaveComposer("Turn on");
        await tab.Socket.DisconnectAsync();
        Assert.False(tab.Socket.IsConnected);

        Assert.True(tab.Save());
        var file = File.ReadAllText(s.Store.FileOf(r));
        Assert.Contains("(kind) mqtt", file);
        Assert.Contains("lamp/#", file);
        var spec = tab.ToSpec();
        Assert.Equal([new MqttSubscription("lamp/#", 1), new MqttSubscription("alerts")], spec.Mqtt.Subscriptions);
        Assert.Equal("lamp/1", spec.Socket.Messages.Single().Event);

        // A refused login shows the broker's reason.
        c.Auth.Fields["password"] = "nope";
        s.Store.SaveFolder(c);
        await tab.Socket.ConnectAsync();
        Assert.False(tab.Socket.IsConnected);
        Assert.Contains("BadUserNameOrPassword", tab.Socket.Status.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
    }
}
