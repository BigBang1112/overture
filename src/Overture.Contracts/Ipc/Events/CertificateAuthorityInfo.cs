namespace Overture.Contracts.Ipc.Events;

/// <param name="CertificatePath">The public certificate file, in PEM format, for users and trust stores.</param>
/// <param name="Thumbprint">The SHA-1 thumbprint that platform certificate stores use as its identifier.</param>
/// <param name="Sha256Fingerprint">The SHA-256 fingerprint to show users when they verify the certificate.</param>
public sealed record CertificateAuthorityInfo(
    string CertificatePath,
    string Subject,
    string Thumbprint,
    string Sha256Fingerprint,
    DateTimeOffset NotAfter);
