using System.IO.Pipes;
using System.Text.Json;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc;

namespace Overture.Cli;

/// <summary>Sends one request to the running Overture desktop and returns its reply.</summary>
internal static class AgentClient
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

    private static readonly AgentError NotRunning = new(
        AgentErrorCode.DesktopNotRunning,
        "The Overture app isn't running, so there are no captures to read. Ask the user to start Overture.");

    public static async Task<AgentReply> SendAsync(AgentRequest request, CancellationToken cancellationToken)
    {
        await using var pipe = new NamedPipeClientStream(
            ".", AgentPipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(ConnectTimeout, cancellationToken);
        }
        catch (Exception exception) when (exception is TimeoutException or IOException)
        {
            return NotRunning;
        }

        try
        {
            await ProxyFraming.WriteAsync<AgentRequest>(pipe, new AgentHello(AgentPipe.ProtocolVersion), cancellationToken);
            switch (await ProxyFraming.ReadAsync<AgentReply>(pipe, cancellationToken))
            {
                case AgentError error:
                    return error;
                case not AgentWelcome:
                    return NotRunning;
            }

            await ProxyFraming.WriteAsync(pipe, request, cancellationToken);
            return await ProxyFraming.ReadAsync<AgentReply>(pipe, cancellationToken) ?? NotRunning;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException)
        {
            return NotRunning;
        }
    }
}
