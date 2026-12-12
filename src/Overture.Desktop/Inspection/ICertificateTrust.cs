using Overture.Contracts.Ipc.Events;

namespace Overture.Desktop.Inspection;

/// <summary>Checks and changes whether this system trusts Overture's certificate authority.</summary>
internal interface ICertificateTrust
{
    /// <summary>Whether Overture can add and remove trust itself; otherwise the user follows instructions.</summary>
    bool CanChangeTrust { get; }

    Task<bool> IsTrustedAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken);

    /// <summary>Adds the authority to the user's trusted roots. Returns false when the user declines.</summary>
    Task<bool> TrustAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken);

    /// <summary>Removes the authority from the user's trusted roots. Returns false when the user declines.</summary>
    Task<bool> RemoveTrustAsync(CertificateAuthorityInfo authority, CancellationToken cancellationToken);
}
