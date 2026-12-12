using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Overture.Proxy.Tunnels;

/// <summary>
/// Validates server certificates the way the platform does. Additional roots can be trusted for upstream
/// connections only, through a PEM bundle named by <see cref="ExtraRootsVariable"/>, for internal CAs and tests.
/// </summary>
internal static class UpstreamTrust
{
    public const string ExtraRootsVariable = "OVERTURE_EXTRA_CA_CERTS";

    private static readonly Lazy<X509Certificate2Collection> ExtraRoots = new(LoadExtraRoots);

    public static bool Validate(
        string host, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors, out string? failure)
    {
        failure = null;
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            failure = "The server did not send a certificate.";
            return false;
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            failure = $"The server's certificate is not valid for {host}.";
            return false;
        }

        if (TrustedByExtraRoots(certificate, chain))
        {
            return true;
        }

        var problems = chain?.ChainStatus.Select(status => status.Status.ToString()).Distinct().ToArray() ?? [];
        failure = problems.Length == 0
            ? "The server's certificate is not trusted."
            : $"The server's certificate is not trusted ({string.Join(", ", problems)}).";
        return false;
    }

    private static bool TrustedByExtraRoots(X509Certificate certificate, X509Chain? presented)
    {
        if (ExtraRoots.Value.Count == 0)
        {
            return false;
        }

        using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(ExtraRoots.Value);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (presented is not null)
        {
            foreach (var element in presented.ChainElements)
            {
                chain.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        return chain.Build(leaf);
    }

    private static X509Certificate2Collection LoadExtraRoots()
    {
        var roots = new X509Certificate2Collection();
        if (Environment.GetEnvironmentVariable(ExtraRootsVariable) is { Length: > 0 } path && File.Exists(path))
        {
            roots.ImportFromPemFile(path);
        }

        return roots;
    }
}
