using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Overture.Contracts.Ipc.Events;

namespace Overture.Proxy.Tunnels;

/// <summary>
/// The per-user root that signs certificates for inspected hosts. It is generated on this machine, its private
/// key never leaves the user's profile, and host certificates are short-lived and kept in memory only.
/// </summary>
internal sealed class CertificateAuthority
{
    public const string CertificateFileName = "overture-ca.pem";
    public const string KeyFileName = "overture-ca-key.pem";

    private const int MaxCachedHosts = 512;
    private static readonly TimeSpan AuthorityLifetime = TimeSpan.FromDays(5 * 365);
    private static readonly TimeSpan HostLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan RenewalMargin = TimeSpan.FromDays(1);

    private readonly X509Certificate2 _certificate;
    private readonly X509Certificate2Collection _chain;
    private readonly ConcurrentDictionary<string, SslStreamCertificateContext> _hosts = new(StringComparer.OrdinalIgnoreCase);

    private CertificateAuthority(X509Certificate2 certificate, string certificatePath)
    {
        _certificate = certificate;
        _chain = [X509CertificateLoader.LoadCertificate(certificate.RawData)];
        Info = new CertificateAuthorityInfo(
            certificatePath,
            certificate.Subject,
            certificate.Thumbprint,
            certificate.GetCertHashString(HashAlgorithmName.SHA256),
            certificate.NotAfter.ToUniversalTime());
    }

    public CertificateAuthorityInfo Info
    {
        get;
    }

    /// <summary>Loads the authority from <paramref name="directory"/>, or returns null if it is missing or expiring.</summary>
    public static CertificateAuthority? Load(string directory)
    {
        var certificatePath = Path.Combine(directory, CertificateFileName);
        var keyPath = Path.Combine(directory, KeyFileName);
        if (!File.Exists(certificatePath) || !File.Exists(keyPath))
        {
            return null;
        }

        var certificate = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
        if (certificate.NotAfter.ToUniversalTime() < DateTime.UtcNow + RenewalMargin)
        {
            certificate.Dispose();
            return null;
        }

        return new CertificateAuthority(certificate, certificatePath);
    }

    public static CertificateAuthority Create(string directory)
    {
        CreatePrivateDirectory(directory);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = new X500DistinguishedNameBuilder();
        name.AddOrganizationName("Overture");
        name.AddCommonName("Overture Local CA " + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)));

        var request = new CertificateRequest(name.Build(), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: true, hasPathLengthConstraint: true, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));

        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now + AuthorityLifetime);

        // Write the key first with owner-only access, so a crash never leaves a certificate without its key.
        WritePrivateFile(Path.Combine(directory, KeyFileName), key.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(Path.Combine(directory, CertificateFileName), certificate.ExportCertificatePem());
        return Load(directory) ?? throw new InvalidOperationException("The new certificate authority could not be loaded.");
    }

    public static void Delete(string directory)
    {
        foreach (var file in new[] { KeyFileName, CertificateFileName })
        {
            File.Delete(Path.Combine(directory, file));
        }
    }

    /// <summary>Returns a certificate context for <paramref name="host"/>, signing a new one when needed.</summary>
    public SslStreamCertificateContext GetContext(string host)
    {
        if (_hosts.TryGetValue(host, out var cached) &&
            cached.TargetCertificate.NotAfter.ToUniversalTime() > DateTime.UtcNow + RenewalMargin)
        {
            return cached;
        }

        if (_hosts.Count >= MaxCachedHosts)
        {
            _hosts.Clear();
        }

        var context = Issue(host);
        _hosts[host] = context;
        return context;
    }

    private static void CreatePrivateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            // The local application data folder is already private to the user.
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void WritePrivateFile(string path, string contents)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var writer = new StreamWriter(path, options);
        writer.Write(contents);
    }

    private SslStreamCertificateContext Issue(string host)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = new X500DistinguishedNameBuilder();
        name.AddCommonName(host);
        var request = new CertificateRequest(name.Build(), key, HashAlgorithmName.SHA256);

        var alternativeNames = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(host, out var address))
        {
            alternativeNames.AddIpAddress(address);
        }
        else
        {
            alternativeNames.AddDnsName(host);
        }

        request.CertificateExtensions.Add(alternativeNames.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication")], critical: false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(
            _certificate, includeKeyIdentifier: true, includeIssuerAndSerial: false));

        var now = DateTimeOffset.UtcNow;
        var notAfter = now + HostLifetime;
        if (notAfter > _certificate.NotAfter)
        {
            notAfter = _certificate.NotAfter;
        }

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using var signed = request.Create(_certificate, now.AddDays(-1), notAfter, serial);
        using var withKey = signed.CopyWithPrivateKey(key);

        // Reload through PKCS#12 so every platform's TLS stack can use the private key.
        var leaf = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), password: null);
        return SslStreamCertificateContext.Create(leaf, _chain, offline: true);
    }
}
