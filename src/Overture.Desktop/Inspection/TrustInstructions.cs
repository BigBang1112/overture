using Overture.Contracts.Ipc.Events;

namespace Overture.Desktop.Inspection;

/// <summary>Steps for trusting and removing Overture's certificate where Overture can't do it itself.</summary>
internal static class TrustInstructions
{
    private const string LinuxDebianAnchor = "/usr/local/share/ca-certificates/overture-ca.crt";
    private const string LinuxFedoraAnchor = "/etc/pki/ca-trust/source/anchors/overture-ca.crt";

    public static string OtherClients(CertificateAuthorityInfo authority)
    {
        return "Some clients keep their own certificate list. Firefox: import the certificate under Settings › " +
            "Privacy & Security › Certificates › View Certificates › Authorities. Node.js: set " +
            $"NODE_EXTRA_CA_CERTS to {authority.CertificatePath}";
    }

    public static string ForTrust(CertificateAuthorityInfo authority)
    {
        var path = authority.CertificatePath;
        if (OperatingSystem.IsWindows())
        {
            return "To trust it yourself, open the certificate file, select Install Certificate, choose Current " +
                "User, and place it in Trusted Root Certification Authorities.";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "Run this in Terminal, then enter your password when asked:\n" +
                $"security add-trusted-cert -r trustRoot -k ~/Library/Keychains/login.keychain-db \"{path}\"\n" +
                "Or open the file in Keychain Access, open the certificate, and set Trust to Always Trust.";
        }

        return "Run the command for your distribution:\n" +
            $"Debian, Ubuntu: sudo cp \"{path}\" {LinuxDebianAnchor} && sudo update-ca-certificates\n" +
            $"Fedora, RHEL: sudo cp \"{path}\" {LinuxFedoraAnchor} && sudo update-ca-trust";
    }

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
