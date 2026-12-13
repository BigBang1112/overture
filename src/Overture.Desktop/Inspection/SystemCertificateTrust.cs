using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Overture.Contracts.Ipc.Events;

namespace Overture.Desktop.Inspection;

/// <summary>
/// Uses the operating system's trust store. On Windows, the current user's trusted roots can be changed directly
/// and Windows asks the user to confirm. Other systems need administrator tools, so the user follows instructions.
/// </summary>
internal sealed class SystemCertificateTrust(ILogger logger) : ICertificateTrust
{
    public bool CanChangeTrust => OperatingSystem.IsWindows();

    public Task<bool> IsTrustedAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        return Task.Run(
            () =>
            {
                try
                {
                    using var certificate = Load(authority);
                    if (certificate is null)
                    {
                        return false;
                    }

                    using var chain = new X509Chain();
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    chain.ChainPolicy.DisableCertificateDownloads = true;
                    return chain.Build(certificate);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    return false;
                }
            },
            cancellationToken);
    }

    public Task<bool> TrustAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        return ChangeStoreAsync(
            authority,
            (store, certificate) =>
            {
                // Windows shows its own confirmation, which the user can decline.
                store.Add(certificate);
                return true;
            },
            cancellationToken);
    }

    public Task<bool> RemoveTrustAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        return ChangeStoreAsync(
            authority,
            (store, _) =>
            {
                var matches = store.Certificates.Find(X509FindType.FindByThumbprint, authority.Thumbprint, validOnly: false);
                try
                {
                    foreach (var match in matches)
                    {
                        store.Remove(match);
                    }
                }
                finally
                {
                    foreach (var match in matches)
                    {
                        match.Dispose();
                    }
                }

                return true;
            },
            cancellationToken);
    }

    /// <summary>Loads the public certificate and checks that it is still the authority the proxy reported.</summary>
    private static X509Certificate2? Load(CertificateAuthorityInfo authority)
    {
        var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(authority.CertificatePath));
        if (string.Equals(certificate.Thumbprint, authority.Thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return certificate;
        }

        certificate.Dispose();
        return null;
    }

    private Task<bool> ChangeStoreAsync(
        CertificateAuthorityInfo authority,
        Func<X509Store, X509Certificate2, bool> change,
        CancellationToken cancellationToken)
    {
        if (!CanChangeTrust)
        {
            return Task.FromResult(false);
        }

        return Task.Run(
            () =>
            {
                try
                {
                    using var certificate = Load(authority);
                    if (certificate is null)
                    {
                        return false;
                    }

                    using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
                    store.Open(OpenFlags.ReadWrite);
                    return change(store, certificate);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    // Declining the Windows confirmation also ends up here.
                    DesktopLog.TrustChangeFailed(logger, exception.GetType().FullName);
                    return false;
                }
            },
            cancellationToken);
    }
}
