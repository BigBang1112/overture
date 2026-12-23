namespace Overture.Contracts.Captures;

/// <summary>
/// TLS parameters of one side of an inspected connection. The key exchange group is not included because the
/// platform does not report it, so Overture makes no claim about post-quantum key agreement.
/// </summary>
/// <param name="CertificateProblem">Why the server's certificate is invalid, if the user allowed it anyway.</param>
public sealed record CapturedTls(string Protocol, string CipherSuite, string? CertificateProblem = null);
