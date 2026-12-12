namespace Overture.Contracts.Ipc.Commands;

/// <summary>Creates the local certificate authority if it does not exist, without turning inspection on.</summary>
public sealed record PrepareCertificateAuthority : ProxyCommand;
