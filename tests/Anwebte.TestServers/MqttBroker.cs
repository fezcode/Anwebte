using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace Anwebte.Protocols.Tests;

/// <summary>An in-process MQTT broker on loopback: plain (Port) and TLS (TlsPort, self-signed, CaPemPath). User "ada" / "pw" when RequireAuth.</summary>
public sealed class MqttBroker : IAsyncDisposable
{
    readonly MqttServer _server;
    public int Port { get; }
    public int TlsPort { get; }
    public string CaPemPath { get; }
    public bool RequireAuth { get; set; }

    MqttBroker(MqttServer server, int port, int tlsPort, string pem) { _server = server; Port = port; TlsPort = tlsPort; CaPemPath = pem; }

    static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public static async Task<MqttBroker> StartAsync()
    {
        var cert = SelfSigned();
        var pem = Path.Combine(Path.GetTempPath(), "anwebte-mqtt-ca-" + Guid.NewGuid().ToString("N") + ".pem");
        File.WriteAllText(pem, cert.ExportCertificatePem());
        var (port, tls) = (FreePort(), FreePort());
        var factory = new MqttServerFactory();
        var options = factory.CreateServerOptionsBuilder()
            .WithDefaultEndpoint().WithDefaultEndpointBoundIPAddress(IPAddress.Loopback).WithDefaultEndpointPort(port)
            .WithEncryptedEndpoint().WithEncryptedEndpointBoundIPAddress(IPAddress.Loopback).WithEncryptedEndpointPort(tls)
            .WithEncryptionCertificate(cert)
            .Build();
        var server = factory.CreateMqttServer(options);
        MqttBroker? self = null;
        server.ValidatingConnectionAsync += e =>
        {
            if (self!.RequireAuth && (e.UserName != "ada" || e.Password != "pw")) e.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
            return Task.CompletedTask;
        };
        await server.StartAsync();
        return self = new MqttBroker(server, port, tls, pem);
    }

    /// <summary>Drops every client (as a broker going away).</summary>
    public async Task DropClientsAsync()
    {
        foreach (var c in await _server.GetClientsAsync()) await c.DisconnectAsync(new MqttServerClientDisconnectOptions { ReasonCode = MqttDisconnectReasonCode.ServerShuttingDown, ReasonString = "going away" });
    }

    public async ValueTask DisposeAsync()
    {
        await _server.StopAsync();
        _server.Dispose();
        try { File.Delete(CaPemPath); } catch (IOException) { }
    }

    static X509Certificate2 SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }
}
