namespace Overture.Contracts;

/// <summary>Turns inspection off and deletes the local certificate authority and its private key.</summary>
public sealed record DeleteCertificateAuthority : ProxyCommand;
