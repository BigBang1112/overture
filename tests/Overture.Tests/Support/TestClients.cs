using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Overture.Tests.Support;

internal static class TestClients
{
    /// <summary>
    /// A client that uses the proxy and trusts the test root, plus Overture's authority when given. Trust is custom
    /// root trust only, never a system store.
    /// </summary>
    public static HttpClient Create(
        Uri proxyAddress,
        X509Certificate2? overtureRoot = null,
        SslProtocols protocols = SslProtocols.None,
        ConcurrentQueue<string>? presentedIssuers = null)
    {
        SocketsHttpHandler? handler = null;
        try
        {
            handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy(proxyAddress, BypassOnLocal: false),
                UseProxy = true,
                UseCookies = false,
                AllowAutoRedirect = false
            };
            handler.SslOptions.EnabledSslProtocols = protocols;
            handler.SslOptions.RemoteCertificateValidationCallback = CreateValidator(overtureRoot, presentedIssuers);
            var client = new HttpClient(handler);
            handler = null;
            return client;
        }
        finally
        {
            handler?.Dispose();
        }
    }

    /// <summary>Validates like a normal client, except that only the test roots are trusted.</summary>
    /// <param name="presentedIssuers">Receives the issuer of each server certificate the client is shown.</param>
    public static RemoteCertificateValidationCallback CreateValidator(
        X509Certificate2? overtureRoot, ConcurrentQueue<string>? presentedIssuers = null)
    {
        return (_, certificate, _, errors) =>
        {
            // The system doesn't trust the test roots, so only chain errors are checked again below.
            if (certificate is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
            {
                return false;
            }

            presentedIssuers?.Enqueue(certificate.Issuer);
            using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.CustomTrustStore.Add(TestCertificate.Root);
            if (overtureRoot is not null)
            {
                chain.ChainPolicy.CustomTrustStore.Add(overtureRoot);
            }

            return chain.Build(leaf);
        };
    }
}
