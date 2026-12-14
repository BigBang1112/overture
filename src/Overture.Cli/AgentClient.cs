using Overture.Contracts;
using Overture.Contracts.Agents;

namespace Overture.Cli;

/// <summary>Sends one request to the running Overture desktop and returns its reply.</summary>
internal static class AgentClient
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

    /// <summary>A little longer than the desktop gives one connection, so its own timeout reports first.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(35);

    private static readonly AgentError NotRunning = new(
        AgentErrorCode.DesktopNotRunning,
        "The Overture app isn't running. Ask the user to start Overture, then try again.");

    /// <summary>The pipe of the desktop that uses the same data folder as this helper.</summary>
    private static readonly string PipeName = AgentPipe.NameFor(DataFolder.FromEnvironment());

    public static async Task<AgentReply> SendAsync(AgentRequest request, CancellationToken cancellationToken)
    {
        return await AgentPipeClient.SendAsync(
            PipeName,
            request,
            ConnectTimeout,
            AnswerTimeout + AgentPipe.ExtraAnswerTime(request),
            cancellationToken) ?? NotRunning;
    }
}
