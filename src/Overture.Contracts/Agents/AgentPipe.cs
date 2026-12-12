using System.Security.Cryptography;
using System.Text;

namespace Overture.Contracts.Agents;

/// <summary>
/// Where the desktop listens for the <c>overture mcp</c> helper, and for a second Overture app that hands over to it.
/// </summary>
public static class AgentPipe
{
    /// <summary>The version of the agent channel's messages; the desktop refuses helpers of another version.</summary>
    public const int ProtocolVersion = 1;

    /// <summary>How much longer than usual the desktop may take to answer: a wait's own timeout.</summary>
    public static TimeSpan ExtraAnswerTime(AgentRequest request)
    {
        return request is WaitForCaptureRequest wait
            ? TimeSpan.FromSeconds(Math.Clamp(wait.TimeoutSeconds, 0, WaitForCaptureRequest.MaxTimeoutSeconds))
            : TimeSpan.Zero;
    }

    /// <summary>
    /// The pipe's name, from Overture's data folder: each user has their own, and so does each test that uses a
    /// folder of its own. On macOS and Linux it names a Unix domain socket, so it stays short.
    /// </summary>
    public static string Name
    {
        get
        {
            var folder = Path.GetFullPath(OvertureDirectories.Data).TrimEnd(Path.DirectorySeparatorChar);
            if (OperatingSystem.IsWindows())
            {
                folder = folder.ToUpperInvariant();
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(folder));
            return "overture-" + Convert.ToHexStringLower(hash.AsSpan(0, 8));
        }
    }
}
