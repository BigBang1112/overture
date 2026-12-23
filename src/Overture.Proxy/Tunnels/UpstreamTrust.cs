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

    /// <param name="allowInvalid">Whether the user accepts an invalid certificate from this host.</param>
    /// <param name="problem">What is wrong with the certificate, also when it is accepted anyway.</param>
    public static bool Validate(
        string host, bool allowInvalid, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors,
        out string? problem)
    {
        problem = null;
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            problem = "The server did not send a certificate.";
            return false;
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            problem = $"The server's certificate is not valid for {host}.";
        }
        else if (TrustedByExtraRoots(certificate, chain))
        {
            return true;
        }
        else
        {
            var statuses = chain?.ChainStatus.Select(status => status.Status.ToString()).Distinct().ToArray() ?? [];
            problem = statuses.Length == 0
                ? "The server's certificate is not trusted."
                : $"The server's certificate is not trusted ({string.Join(", ", statuses)}).";
        }

        if (allowInvalid)
        {
            return true;
        }

        problem += $" To accept it anyway, add {host} to Allowed invalid certificates in Settings.";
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
