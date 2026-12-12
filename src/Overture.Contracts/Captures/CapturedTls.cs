namespace Overture.Contracts.Captures;

/// <summary>
/// TLS parameters of one side of an inspected connection. The key exchange group is not included because the
/// platform does not report it, so post-quantum key agreement cannot be confirmed.
/// </summary>
public sealed record CapturedTls(string Protocol, string CipherSuite);
