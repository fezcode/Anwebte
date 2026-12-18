using System.Buffers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace Anwebte.Protocols;

/// <summary>How to reach a broker: mqtt://, mqtts://, ws:// or wss://, the request's MQTT block, credentials, and TLS as the engine judges it.</summary>
public sealed record MqttConnectOptions(Uri Url, MqttSpec Spec, string? UserName, string? Password,
    RemoteCertificateValidationCallback CertificatePolicy, X509Certificate2? ClientCertificate, int MaxMessages = 10_000);

public static class MqttConnect
{
    public static MqttConnectOptions For(HttpEngine engine, Uri url, MqttSpec spec, string? user, string? password, RequestSettings settings) =>
        new(url, spec, user, password, engine.CertificatePolicy(settings.VerifyTls), engine.ClientCertificateFor(url));
}

/// <summary>
/// An MQTT connection as a timeline: received publications ("in", Event = topic, Type = qos and retain), what this side
/// published ("out"), subscriptions, and the close with the broker's reason.
/// </summary>
public sealed class MqttSession : IStreamSession
{
    readonly IMqttClient _client;
    readonly MqttConnectOptions _options;
    readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _closed;
    bool _closing;

    public MessageLog Log { get; }
    public bool IsOpen => Volatile.Read(ref _closed) == 0;
    public Task Completion => _done.Task;

    MqttSession(IMqttClient client, MqttConnectOptions options)
    {
        _client = client;
        _options = options;
        Log = new MessageLog(options.MaxMessages);
    }

    public static async Task<MqttSession> ConnectAsync(MqttConnectOptions o, CancellationToken ct)
    {
        var spec = o.Spec;
        var client = new MqttClientFactory().CreateMqttClient();
        var session = new MqttSession(client, o);
        var b = new MqttClientOptionsBuilder()
            .WithClientId(spec.ClientId.Length > 0 ? spec.ClientId : "anwebte-" + Guid.NewGuid().ToString("N")[..10])
            .WithProtocolVersion(spec.Version == "3.1.1" ? MqttProtocolVersion.V311 : MqttProtocolVersion.V500)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(Math.Clamp(spec.KeepAliveSeconds, 0, 65535)))
            .WithTimeout(TimeSpan.FromSeconds(15));
        b = spec.Version == "3.1.1" ? b.WithCleanSession(spec.CleanStart) : b.WithCleanStart(spec.CleanStart);
        var scheme = o.Url.Scheme.ToLowerInvariant();
        var tls = scheme is "mqtts" or "wss" or "ssl";
        if (scheme is "ws" or "wss") b = b.WithWebSocketServer(w => w.WithUri(o.Url.ToString()));
        else if (scheme is "mqtt" or "mqtts" or "tcp" or "ssl") b = b.WithTcpServer(o.Url.Host, o.Url.IsDefaultPort || o.Url.Port <= 0 ? (tls ? 8883 : 1883) : o.Url.Port);
        else throw new ProtocolException($"{o.Url.Scheme}:// is not an MQTT address: use mqtt://, mqtts://, ws:// or wss://.");
        if (tls)
            b = b.WithTlsOptions(t =>
            {
                t.UseTls();
                t.WithTargetHost(o.Url.Host);
                t.WithCertificateValidationHandler(e => o.CertificatePolicy(o, e.Certificate, e.Chain, e.SslPolicyErrors));
                if (o.ClientCertificate is { } cert) t.WithClientCertificates([cert]);
            });
        if (o.UserName is { Length: > 0 } user) b = b.WithCredentials(user, o.Password ?? "");
        if (spec.WillTopic.Length > 0)
            b = b.WithWillTopic(spec.WillTopic).WithWillPayload(Encoding.UTF8.GetBytes(spec.WillPayload))
                .WithWillQualityOfServiceLevel((MqttQualityOfServiceLevel)Math.Clamp(spec.WillQos, 0, 2)).WithWillRetain(spec.WillRetain);

        client.ApplicationMessageReceivedAsync += e => { session.OnMessage(e.ApplicationMessage); return Task.CompletedTask; };
        client.DisconnectedAsync += e => { session.OnDisconnected(e); return Task.CompletedTask; };
        try
        {
            var result = await client.ConnectAsync(b.Build(), ct).ConfigureAwait(false);
            if (result.ResultCode != MqttClientConnectResultCode.Success)
                throw new ProtocolException($"The broker refused the connection: {result.ResultCode}{(result.ReasonString is { Length: > 0 } r ? " · " + r : "")}");
        }
        catch (MQTTnet.Adapter.MqttConnectingFailedException e)
        {
            client.Dispose();
            // The message names the broker's result code, e.g. "Connecting with MQTT server failed (BadUserNameOrPassword)."
            throw new ProtocolException($"The broker refused the connection: {e.Message}", e);
        }
        catch (Exception e) when (e is MQTTnet.Exceptions.MqttCommunicationException or System.Net.Sockets.SocketException or IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            client.Dispose();
            var why = Innermost(e).Message;
            throw new ProtocolException($"Could not connect to {o.Url.Host}:{(o.Url.Port > 0 ? o.Url.Port : tls ? 8883 : 1883)}: {why}", e);
        }
        session.Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "open", $"Connected to {o.Url} · MQTT {spec.Version}", 0));
        foreach (var sub in spec.Subscriptions) await session.SubscribeAsync(sub, ct).ConfigureAwait(false);
        return session;
    }

    static Exception Innermost(Exception e)
    {
        while (e.InnerException is { } i) e = i;
        return e;
    }

    public async Task SubscribeAsync(MqttSubscription sub, CancellationToken ct = default)
    {
        try
        {
            var r = await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter(f => f.WithTopic(sub.Topic).WithQualityOfServiceLevel((MqttQualityOfServiceLevel)Math.Clamp(sub.Qos, 0, 2))).Build(), ct).ConfigureAwait(false);
            foreach (var item in r.Items)
            {
                var ok = (int)item.ResultCode <= 2;
                Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", ok ? "subscribe" : "error",
                    ok ? $"Subscribed to {sub.Topic} (granted qos{(int)item.ResultCode})" : $"The broker refused {sub.Topic}: {item.ResultCode}", 0));
            }
        }
        catch (Exception e) when (e is MQTTnet.Exceptions.MqttCommunicationException or InvalidOperationException)
        {
            Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "error", $"Could not subscribe to {sub.Topic}: {e.Message}", 0));
        }
    }

    void OnMessage(MqttApplicationMessage m)
    {
        var bytes = m.Payload.ToArray();
        string data;
        var type = $"qos{(int)m.QualityOfServiceLevel}" + (m.Retain ? " · retained" : "");
        try { data = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { data = Convert.ToBase64String(bytes); type += " · binary"; }
        var truncated = data.Length > 1_000_000;
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "in", type, truncated ? data[..1_000_000] : data, bytes.Length, truncated, m.Topic));
    }

    void OnDisconnected(MqttClientDisconnectedEventArgs e)
    {
        if (!e.ClientWasConnected && Volatile.Read(ref _closed) == 0 && Log.Count == 0) return; // a refused connect: ConnectAsync reports it
        var why = _closing ? "Closed"
            : e.Reason != MqttClientDisconnectReason.NormalDisconnection || e.ReasonString is { Length: > 0 }
                ? $"Closed by the broker: {e.Reason}{(e.ReasonString is { Length: > 0 } r ? " · " + r : "")}"
                : e.Exception is { } ex ? "Connection lost: " + Innermost(ex).Message : "Closed by the broker";
        Closed(why);
    }

    void Closed(string why)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "system", "close", why, 0));
        _done.TrySetResult();
    }

    /// <summary>Publishes <paramref name="data"/> to <paramref name="eventName"/> (the topic) with the request's QoS and retain.</summary>
    public async Task SendAsync(string data, string? eventName = null)
    {
        if (eventName is not { Length: > 0 } topic) throw new ProtocolException("Give a topic to publish to.");
        if (!IsOpen) throw new ProtocolException("The connection is closed.");
        var qos = (MqttQualityOfServiceLevel)Math.Clamp(_options.Spec.Qos, 0, 2);
        var message = new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(data).WithQualityOfServiceLevel(qos).WithRetainFlag(_options.Spec.Retain).Build();
        try
        {
            var r = await _client.PublishAsync(message).ConfigureAwait(false);
            if (!r.IsSuccess) throw new ProtocolException($"The broker did not take the message: {r.ReasonCode}{(r.ReasonString is { Length: > 0 } s ? " · " + s : "")}");
        }
        catch (Exception e) when (e is MQTTnet.Exceptions.MqttCommunicationException or InvalidOperationException or ArgumentException)
        {
            throw new ProtocolException("Could not publish: " + e.Message, e);
        }
        Log.Add(new ProtocolMessage(DateTimeOffset.Now, "out", $"qos{(int)qos}" + (_options.Spec.Retain ? " · retained" : ""), data, Encoding.UTF8.GetByteCount(data), Event: topic));
    }

    public async Task CloseAsync()
    {
        if (!IsOpen) return;
        _closing = true;
        try
        {
            await _client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().WithReason(MqttClientDisconnectOptionsReason.NormalDisconnection).Build()).ConfigureAwait(false);
        }
        catch (Exception e) when (e is MQTTnet.Exceptions.MqttCommunicationException or InvalidOperationException or ObjectDisposedException) { }
        Closed("Closed");
    }

    public async ValueTask DisposeAsync()
    {
        if (IsOpen) await CloseAsync().ConfigureAwait(false);
        _client.Dispose();
    }
}
