namespace Overture.Contracts.Captures;

/// <summary>
/// TLS parameters of one side of an inspected connection. The key exchange group is not included because the
/// platform does not report it, so Overture makes no claim about post-quantum key agreement.
/// </summary>
public sealed record CapturedTls(string Protocol, string CipherSuite);
