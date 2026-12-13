using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Overture.Proxy.Tunnels;

/// <summary>A host's certificate context and the leaf that owns its private key.</summary>
internal sealed record HostCertificate(SslStreamCertificateContext Context, X509Certificate2 Leaf);
