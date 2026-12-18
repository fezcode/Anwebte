using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Anwebte.Core.State;

namespace Anwebte.Mock.Capture;

/// <summary>
/// The capture proxy's own root certificate: made once per machine, kept (with its private key) in the app's settings
/// folder through the data protector (DPAPI in the app), never in a workspace. HTTPS is opened only for clients that
/// trust it, which on Windows means the user installed it with <see cref="Install"/> (Windows asks to confirm);
/// <see cref="Uninstall"/> removes exactly this certificate again.
/// </summary>
public sealed class CaptureRoot : IDisposable
{
    const string FileName = "capture-root.bin";
    const string Subject = "CN=ANWEBTE capture root (this computer only), O=ANWEBTE";
    readonly ConcurrentDictionary<string, X509Certificate2> _leaves = new(StringComparer.OrdinalIgnoreCase);

    public X509Certificate2 Certificate { get; }

    CaptureRoot(X509Certificate2 certificate) => Certificate = certificate;

    public static CaptureRoot LoadOrCreate(string dir, ISecretProtector protector)
    {
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, FileName);
        if (File.Exists(file))
        {
            try { return new CaptureRoot(X509CertificateLoader.LoadPkcs12(protector.Unprotect(File.ReadAllBytes(file)), null, X509KeyStorageFlags.Exportable)); }
            catch (CryptographicException) { /* unreadable (another user, damaged): make a new one */ }
        }
        using var key = RSA.Create(2048);
        var req = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        var pfx = cert.Export(X509ContentType.Pfx);
        Core.Storage.AtomicFile.WriteAllBytes(file, protector.Protect(pfx));
        return new CaptureRoot(X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable));
    }

    /// <summary>A certificate for <paramref name="host"/> signed by this root (made once per host and kept in memory).</summary>
    public X509Certificate2 LeafFor(string host) => _leaves.GetOrAdd(host.ToLowerInvariant(), h =>
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={h}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(h, out var ip)) san.AddIpAddress(ip); else san.AddDnsName(h);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Certificate, true, false));
        var serial = RandomNumberGenerator.GetBytes(12);
        serial[0] &= 0x7F;
        using var issued = req.Create(Certificate, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(397), serial);
        return X509CertificateLoader.LoadPkcs12(issued.CopyWithPrivateKey(key).Export(X509ContentType.Pfx), null);
    });

    /// <summary>Whether this root is in the current user's trusted roots.</summary>
    public bool IsInstalled()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, Certificate.Thumbprint, false).Count > 0;
    }

    /// <summary>Adds the root (public part only) to the current user's trusted roots. Windows asks the user to confirm.</summary>
    public void Install()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(X509CertificateLoader.LoadCertificate(Certificate.RawData));
    }

    /// <summary>Removes exactly this root from the current user's trusted roots.</summary>
    public void Uninstall()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        foreach (var c in store.Certificates.Find(X509FindType.FindByThumbprint, Certificate.Thumbprint, false)) store.Remove(c);
    }

    public void Dispose()
    {
        foreach (var leaf in _leaves.Values) leaf.Dispose();
        _leaves.Clear();
        Certificate.Dispose();
    }
}
