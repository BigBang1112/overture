using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Overture.Tests.Support;

internal static class TestCertificate
{
    private static readonly Lazy<X509Certificate2> LazyRoot = new(CreateRoot);

    /// <summary>
    /// A short-lived test root that signs origin certificates. Test clients and test proxies trust it through custom
    /// root trust only.
    /// </summary>
    public static X509Certificate2 Root => LazyRoot.Value;

    /// <summary>A loopback server certificate signed by <see cref="Root"/>.</summary>
    public static X509Certificate2 Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = CreateServerRequest(key);
        request.CertificateExtensions.Add(
            X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, true, false));
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using var issued = request.Create(Root, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1), serial);
        using var certificate = issued.CopyWithPrivateKey(key);
        return Reload(certificate);
    }

    /// <summary>A self-signed loopback server certificate that nothing trusts.</summary>
    public static X509Certificate2 CreateUntrusted()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = CreateServerRequest(key)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return Reload(certificate);
    }

    private static CertificateRequest CreateServerRequest(ECDsa key)
    {
        var request = new CertificateRequest("CN=Overture Test Origin", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        return request;
    }

    private static X509Certificate2 CreateRoot()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Overture Test Root", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, critical: true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        // The root only signs, so its key stays in memory. A reload would store it in the user's profile on Windows,
        // and this static is never disposed to remove it.
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    /// <summary>
    /// Reloads so the private key is usable by SslStream on every platform. On Windows the key is stored in the user's
    /// profile until the returned certificate is disposed.
    /// </summary>
    private static X509Certificate2 Reload(X509Certificate2 certificate)
    {
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null);
    }
}
