using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Anwebte.Core.Network;

/// <summary>A certificate or proxy setting that cannot be used (missing file, wrong passphrase); shown as the request's error.</summary>
public sealed class NetworkConfigException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A client certificate for hosts matching <see cref="Host"/> ("api.example.com", "*.example.com", "host:port").
/// Either a PFX (with passphrase) or a PEM certificate and key pair.
/// </summary>
public sealed record ClientCertificate(string Host, string? PfxPath, string? CrtPath, string? KeyPath, string? Passphrase)
{
    public static bool Matches(string pattern, string host, int port)
    {
        var p = pattern.Trim().ToLowerInvariant();
        var h = host.ToLowerInvariant();
        var colon = p.LastIndexOf(':');
        if (colon > 0 && int.TryParse(p[(colon + 1)..], out var pp))
        {
            if (pp != port) return false;
            p = p[..colon];
        }
        if (p.StartsWith("*.", StringComparison.Ordinal)) return h.EndsWith(p[1..], StringComparison.Ordinal) && h.Length > p.Length - 1;
        return p == h;
    }

    /// <summary>More specific patterns win: exact host with port, exact host, then wildcards.</summary>
    public int Specificity => (Host.Contains(':') ? 2 : 0) + (Host.StartsWith("*.", StringComparison.Ordinal) ? 0 : 4) + Host.Length / 100;

    public X509Certificate2 Load()
    {
        try
        {
            if (!string.IsNullOrEmpty(PfxPath))
            {
                if (!File.Exists(PfxPath)) throw new NetworkConfigException($"Client certificate file not found: {PfxPath}");
                return X509CertificateLoader.LoadPkcs12FromFile(PfxPath, Passphrase, X509KeyStorageFlags.Exportable);
            }
            if (string.IsNullOrEmpty(CrtPath) || string.IsNullOrEmpty(KeyPath)) throw new NetworkConfigException($"The client certificate for {Host} needs a PFX file or a certificate and key.");
            foreach (var f in new[] { CrtPath, KeyPath })
                if (!File.Exists(f)) throw new NetworkConfigException($"Client certificate file not found: {f}");
            using var pem = string.IsNullOrEmpty(Passphrase)
                ? X509Certificate2.CreateFromPemFile(CrtPath, KeyPath)
                : X509Certificate2.CreateFromEncryptedPemFile(CrtPath, Passphrase, KeyPath);
            // Windows TLS needs a key it can persist; a PFX round trip gives it one.
            return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pfx), null);
        }
        catch (CryptographicException e)
        {
            throw new NetworkConfigException($"Could not read the client certificate {PfxPath ?? CrtPath} for {Host}: {e.Message}", e);
        }
    }
}

public enum ProxyMode { None, System, Environment, Custom }

public sealed record ProxySettings(ProxyMode Mode = ProxyMode.None, string? HttpProxy = null, string? HttpsProxy = null,
    string Bypass = "", string? Username = null, string? Password = null)
{
    public static readonly ProxySettings Off = new();
}

/// <summary>Certificates and proxy the engine applies to every request (app-wide settings, secrets already filled in).</summary>
public sealed record NetworkProfile(IReadOnlyList<ClientCertificate> ClientCertificates, string? CaBundlePath, ProxySettings Proxy)
{
    public static readonly NetworkProfile Empty = new([], null, ProxySettings.Off);

    public ClientCertificate? CertificateFor(Uri uri) =>
        ClientCertificates.Where(c => ClientCertificate.Matches(c.Host, uri.Host, uri.Port)).OrderByDescending(c => c.Specificity).FirstOrDefault();

    public X509Certificate2Collection LoadCaBundle()
    {
        if (string.IsNullOrEmpty(CaBundlePath)) return [];
        if (!File.Exists(CaBundlePath)) throw new NetworkConfigException($"CA certificate file not found: {CaBundlePath}");
        var collection = new X509Certificate2Collection();
        try { collection.ImportFromPemFile(CaBundlePath); }
        catch (CryptographicException e) { throw new NetworkConfigException($"Could not read the CA certificates in {CaBundlePath}: {e.Message}", e); }
        if (collection.Count == 0) throw new NetworkConfigException($"No PEM certificates found in {CaBundlePath}");
        return collection;
    }
}
