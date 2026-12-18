using System.Diagnostics;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Network;
using Anwebte.Core.State;

namespace Anwebte.Protocols.Tests;

public sealed class MqttTests : IAsyncLifetime
{
    MqttBroker _broker = null!;
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "anwebte-mqtt-tests", Guid.NewGuid().ToString("N"));
    readonly List<IStreamSession> _open = new();

    public async Task InitializeAsync() => _broker = await MqttBroker.StartAsync();
    public async Task DisposeAsync()
    {
        foreach (var s in _open) await s.DisposeAsync();
        await _broker.DisposeAsync();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    static async Task Until(Func<bool> c, Func<string>? why = null, int ms = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!c()) { if (sw.ElapsedMilliseconds > ms) throw new TimeoutException(why?.Invoke()); await Task.Delay(10); }
    }

    async Task<MqttSession> Connect(string url, MqttSpec? spec = null, string? user = null, string? password = null, NetworkProfile? network = null)
    {
        var engine = new HttpEngine(new CookieJar(), _tmp);
        if (network is not null) engine.Network = network;
        var s = await MqttSession.ConnectAsync(MqttConnect.For(engine, new Uri(url), spec ?? new MqttSpec(), user, password, new RequestSettings()), CancellationToken.None);
        _open.Add(s);
        return s;
    }

    static string Describe(IStreamSession s) => string.Join(" | ", s.Log.Snapshot().Select(m => $"{m.Direction}:{m.Type}:{m.Event}:{m.Data}"));

    [Fact]
    public async Task Mqtt_ConnectSubscribePublish()
    {
        var spec = new MqttSpec();
        spec.Subscriptions.Add(new MqttSubscription("shop/#", 1));
        var s = await Connect($"mqtt://127.0.0.1:{_broker.Port}", spec);
        Assert.Contains(s.Log.Snapshot(), m => m.Type == "open");
        await Until(() => s.Log.Snapshot().Any(m => m.Data.Contains("Subscribed to shop/#")), () => Describe(s));
        await s.SendAsync("hi", "shop/a");
        await Until(() => s.Log.Snapshot().Any(m => m.Direction == "in" && m.Event == "shop/a" && m.Data == "hi"), () => Describe(s));
        Assert.Contains(s.Log.Snapshot(), m => m.Direction == "out" && m.Event == "shop/a");
        await Assert.ThrowsAsync<ProtocolException>(() => s.SendAsync("no topic"));
        await s.CloseAsync();
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(s.IsOpen);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("3.1.1")]
    public async Task Mqtt_V5_And_V311(string version)
    {
        var spec = new MqttSpec { Version = version, ClientId = "anwebte-" + version.Replace(".", "") };
        spec.Subscriptions.Add(new MqttSubscription("v/" + version, 0));
        var s = await Connect($"mqtt://127.0.0.1:{_broker.Port}", spec);
        Assert.Contains(s.Log.Snapshot(), m => m.Type == "open" && m.Data.Contains("MQTT " + version));
        await Until(() => s.Log.Snapshot().Any(m => m.Data.Contains("Subscribed")), () => Describe(s));
        await s.SendAsync("{\"x\":1}", "v/" + version);
        await Until(() => s.Log.Snapshot().Any(m => m.Direction == "in" && m.Data == "{\"x\":1}"), () => Describe(s));
    }

    [Fact]
    public async Task Mqtt_Retained_And_Wildcards()
    {
        var publisher = await Connect($"mqtt://127.0.0.1:{_broker.Port}", new MqttSpec { Retain = true, Qos = 1 });
        await publisher.SendAsync("on", "cfg/light");
        await publisher.SendAsync("deep", "cfg/light/x");
        var spec = new MqttSpec();
        spec.Subscriptions.Add(new MqttSubscription("cfg/+", 1));
        var s = await Connect($"mqtt://127.0.0.1:{_broker.Port}", spec);
        await Until(() => s.Log.Snapshot().Any(m => m.Direction == "in" && m.Event == "cfg/light"), () => Describe(s));
        var m = s.Log.Snapshot().First(m => m.Direction == "in" && m.Event == "cfg/light");
        Assert.Equal("on", m.Data);
        Assert.Contains("retained", m.Type);
        Assert.Contains("qos1", m.Type);
        await Task.Delay(200);
        Assert.DoesNotContain(s.Log.Snapshot(), x => x.Event == "cfg/light/x");
    }

    [Fact]
    public async Task Mqtt_Refused_ShowsReason()
    {
        _broker.RequireAuth = true;
        var e = await Assert.ThrowsAsync<ProtocolException>(() => Connect($"mqtt://127.0.0.1:{_broker.Port}", null, "ada", "wrong"));
        Assert.Contains("BadUserNameOrPassword", e.Message.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
        var old = await Assert.ThrowsAsync<ProtocolException>(() => Connect($"mqtt://127.0.0.1:{_broker.Port}", new MqttSpec { Version = "3.1.1" }, "ada", "wrong"));
        Assert.Contains("refused", old.Message);
        var ok = await Connect($"mqtt://127.0.0.1:{_broker.Port}", null, "ada", "pw");
        Assert.True(ok.IsOpen);
        var down = await Assert.ThrowsAsync<ProtocolException>(() => Connect("mqtt://127.0.0.1:1"));
        Assert.Contains("127.0.0.1:1", down.Message);
    }

    [Fact]
    public async Task Mqtt_BrokerDrops()
    {
        var s = await Connect($"mqtt://127.0.0.1:{_broker.Port}");
        await _broker.DropClientsAsync();
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(s.IsOpen);
        var close = s.Log.Snapshot().Last(m => m.Type == "close");
        Assert.Contains("ServerShuttingDown", close.Data.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mqtt_Tls_WithCustomCa()
    {
        var spec = new MqttSpec();
        spec.Subscriptions.Add(new MqttSubscription("t", 0));
        var s = await Connect($"mqtts://localhost:{_broker.TlsPort}", spec, network: new NetworkProfile([], _broker.CaPemPath, ProxySettings.Off));
        await s.SendAsync("secure", "t");
        await Until(() => s.Log.Snapshot().Any(m => m.Direction == "in" && m.Data == "secure"), () => Describe(s));
        var e = await Assert.ThrowsAsync<ProtocolException>(() => Connect($"mqtts://localhost:{_broker.TlsPort}"));
        Assert.Contains("certificate", e.Message, StringComparison.OrdinalIgnoreCase);
    }
}
