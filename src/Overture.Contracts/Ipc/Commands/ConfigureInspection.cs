namespace Overture.Contracts.Ipc.Commands;

/// <summary>Turns HTTPS inspection on or off, creating the certificate authority if needed.</summary>
/// <param name="ExcludedHosts">Host names or <c>*.domain</c> patterns to tunnel without decrypting.</param>
public sealed record ConfigureInspection(bool Enabled, IReadOnlyList<string> ExcludedHosts) : ProxyCommand;
