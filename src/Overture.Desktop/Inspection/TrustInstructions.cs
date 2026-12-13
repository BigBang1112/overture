using Overture.Contracts.Ipc.Events;

namespace Overture.Desktop.Inspection;

/// <summary>Steps for removing trust in Overture's certificate manually.</summary>
internal static class TrustInstructions
{
    private const string LinuxDebianAnchor = "/usr/local/share/ca-certificates/overture-ca.crt";
    private const string LinuxFedoraAnchor = "/etc/pki/ca-trust/source/anchors/overture-ca.crt";

    public static string ForRemoval(CertificateAuthorityInfo authority)
    {
        var name = CommonName(authority);
        if (OperatingSystem.IsWindows())
        {
            return "To stop trusting it yourself, open certmgr.msc, go to Trusted Root Certification Authorities › " +
                $"Certificates, and delete \"{name}\".";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "To stop trusting it, run this in Terminal:\n" +
                $"security delete-certificate -c \"{name}\" ~/Library/Keychains/login.keychain-db";
        }

        return "To stop trusting it, run the command for your distribution:\n" +
            $"Debian, Ubuntu: sudo rm {LinuxDebianAnchor} && sudo update-ca-certificates --fresh\n" +
            $"Fedora, RHEL: sudo rm {LinuxFedoraAnchor} && sudo update-ca-trust";
    }

    private static string CommonName(CertificateAuthorityInfo authority)
    {
        const string prefix = "CN=";
        var subject = authority.Subject;
        if (!subject.StartsWith(prefix, StringComparison.Ordinal))
        {
            return subject;
        }

        var end = subject.IndexOf(',', StringComparison.Ordinal);
        return end < 0 ? subject[prefix.Length..] : subject[prefix.Length..end];
    }
}
