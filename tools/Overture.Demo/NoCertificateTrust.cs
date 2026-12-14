using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Inspection;

namespace Overture.Demo;

/// <summary>Keeps the demo away from the system trust store; it never inspects HTTPS.</summary>
internal sealed class NoCertificateTrust : ICertificateTrust
{
    public bool CanChangeTrust => false;

    public Task<bool> IsTrustedAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        return Task.FromResult(false);
    }

    public Task<bool> TrustAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        return Task.FromResult(false);
    }

    public Task<bool> RemoveTrustAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        return Task.FromResult(false);
    }
}
