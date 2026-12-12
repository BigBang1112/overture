namespace Overture.Proxy.Tunnels;

/// <summary>An immutable view of the inspection settings, swapped atomically when they change.</summary>
internal sealed record InspectionSnapshot(bool Enabled, CertificateAuthority? Authority, IReadOnlyList<string> ExcludedHosts);
