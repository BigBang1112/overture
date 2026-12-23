namespace Overture.Contracts.Ipc.Events;

/// <param name="Enabled">Whether the proxy decrypts HTTPS tunnels for hosts that are not excluded.</param>
/// <param name="Authority">The local certificate authority, when one exists.</param>
/// <param name="Error">Why the last inspection command could not be carried out.</param>
public sealed record InspectionChanged(
    bool Enabled,
    IReadOnlyList<string> ExcludedHosts,
    IReadOnlyList<string> InvalidCertificateHosts,
    CertificateAuthorityInfo? Authority,
    string? Error) : ProxyEvent;
