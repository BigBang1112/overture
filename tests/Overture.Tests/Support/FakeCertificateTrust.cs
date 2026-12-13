using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Inspection;

namespace Overture.Tests.Support;

/// <summary>Stands in for the system trust store, which tests must never change.</summary>
internal sealed class FakeCertificateTrust(bool declineFirstTrustRequest = false) : ICertificateTrust
{
    private readonly HashSet<string> _trusted = new(StringComparer.OrdinalIgnoreCase);

    public bool CanChangeTrust => true;

    public int TrustRequests { get; private set; }

    public int RemovalRequests { get; private set; }
    public Func<CertificateAuthorityInfo, CancellationToken, Task<bool>>? CheckTrust { get; init; }

    public Task<bool> IsTrustedAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        return CheckTrust?.Invoke(authority, cancellationToken) ?? Task.FromResult(_trusted.Contains(authority.Thumbprint));
    }

    public Task<bool> TrustAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        TrustRequests++;
        if (declineFirstTrustRequest && TrustRequests == 1)
        {
            return Task.FromResult(false);
        }

        _trusted.Add(authority.Thumbprint);
        return Task.FromResult(true);
    }

    public Task<bool> RemoveTrustAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        RemovalRequests++;
        _trusted.Remove(authority.Thumbprint);
        return Task.FromResult(true);
    }
}
