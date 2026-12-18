using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Anwebte.Protocols.Tests.Shop;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Anwebte.Protocols.Tests;

/// <summary>The shop.Catalog service with server reflection, over h2c (Url) and TLS with a self-signed certificate (TlsUrl).</summary>
public sealed class GrpcServer : IAsyncDisposable
{
    readonly WebApplication _app;
    public string Url { get; }
    public string TlsUrl { get; }
    public string CaPemPath { get; }
    public static int FailCalls;

    GrpcServer(WebApplication app, string url, string tlsUrl, string pem) { _app = app; Url = url; TlsUrl = tlsUrl; CaPemPath = pem; }

    public static async Task<GrpcServer> StartAsync()
    {
        var cert = SelfSigned();
        var pem = Path.Combine(Path.GetTempPath(), "anwebte-grpc-ca-" + Guid.NewGuid().ToString("N") + ".pem");
        File.WriteAllText(pem, cert.ExportCertificatePem());
        var b = WebApplication.CreateBuilder();
        b.Logging.ClearProviders();
        b.Services.AddGrpc();
        b.Services.AddGrpcReflection();
        b.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0, o => o.Protocols = HttpProtocols.Http2);
            k.Listen(IPAddress.Loopback, 0, o => { o.Protocols = HttpProtocols.Http1AndHttp2; o.UseHttps(cert); });
        });
        var app = b.Build();
        app.MapGrpcService<CatalogService>();
        app.MapGrpcReflectionService();
        await app.StartAsync();
        var urls = app.Urls.ToList();
        return new GrpcServer(app, urls.First(u => u.StartsWith("http://")), urls.First(u => u.StartsWith("https://")).Replace("127.0.0.1", "localhost"), pem);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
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
        return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
    }
}

public sealed class CatalogService : Catalog.CatalogBase
{
    public override Task<Shapes> Echo(Shapes request, ServerCallContext context) => Task.FromResult(request);

    public override async Task<Item> GetItem(ItemRequest request, ServerCallContext context)
    {
        await context.WriteResponseHeadersAsync(new Metadata { { "x-served-by", "test" } });
        context.ResponseTrailers.Add("x-trailer", "t1");
        var user = context.RequestHeaders.GetValue("x-user");
        return new Item { Id = request.Id, Name = $"item {request.Id}" + (user is null ? "" : " for " + user) };
    }

    public override async Task ListItems(ListRequest request, IServerStreamWriter<Item> responseStream, ServerCallContext context)
    {
        for (var i = 1; i <= request.Count; i++)
        {
            if (request.DelayMs > 0) await Task.Delay(request.DelayMs, context.CancellationToken);
            await responseStream.WriteAsync(new Item { Id = i, Name = "item " + i });
        }
    }

    public override async Task<Summary> AddItems(IAsyncStreamReader<Item> requestStream, ServerCallContext context)
    {
        var s = new Summary();
        await foreach (var item in requestStream.ReadAllAsync(context.CancellationToken)) { s.Count++; s.Names.Add(item.Name); }
        return s;
    }

    public override async Task Chat(IAsyncStreamReader<ChatLine> requestStream, IServerStreamWriter<ChatLine> responseStream, ServerCallContext context)
    {
        await foreach (var line in requestStream.ReadAllAsync(context.CancellationToken))
            await responseStream.WriteAsync(new ChatLine { Text = "echo: " + line.Text });
    }

    public override async Task<Google.Protobuf.WellKnownTypes.Empty> Fail(FailRequest request, ServerCallContext context)
    {
        Interlocked.Increment(ref GrpcServer.FailCalls);
        if (request.SleepMs > 0) await Task.Delay(request.SleepMs, context.CancellationToken);
        context.ResponseTrailers.Add("why", "testing");
        throw new RpcException(new Status((StatusCode)request.Code, request.Message));
    }
}
