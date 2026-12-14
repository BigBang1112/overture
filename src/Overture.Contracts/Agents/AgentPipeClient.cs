using System.IO.Pipes;
using System.Text.Json;
using Overture.Contracts.Ipc;

namespace Overture.Contracts.Agents;

/// <summary>Sends one request to the running Overture desktop over its <see cref="AgentPipe"/>.</summary>
public static class AgentPipeClient
{
    /// <summary>
    /// Says hello, sends the request, and returns the reply: the desktop's error when it refuses the helper's
    /// version or doesn't answer within <paramref name="answerTimeout"/>, or null when no desktop accepts the connection.
    /// </summary>
    /// <param name="pipeName">The desktop's pipe; see <see cref="AgentPipe.NameFor"/>.</param>
    public static async Task<AgentReply?> SendAsync(
        string pipeName,
        AgentRequest request,
        TimeSpan connectTimeout,
        TimeSpan answerTimeout,
        CancellationToken cancellationToken)
    {
        await using var pipe = new NamedPipeClientStream(
            ".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(connectTimeout, cancellationToken);
        }
        catch (Exception exception) when (exception is TimeoutException or IOException)
        {
            return null;
        }

        // A desktop that stops responding would otherwise keep the caller waiting for good.
        using var answer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        answer.CancelAfter(answerTimeout);
        try
        {
            await ProxyFraming.WriteAsync<AgentRequest>(pipe, new AgentHello(AgentPipe.ProtocolVersion), answer.Token);
            switch (await ProxyFraming.ReadAsync<AgentReply>(pipe, answer.Token))
            {
                case AgentError error:
                    return error;
                case not AgentWelcome:
                    return null;
            }

            await ProxyFraming.WriteAsync(pipe, request, answer.Token);
            return await ProxyFraming.ReadAsync<AgentReply>(pipe, answer.Token);
        }
        catch (OperationCanceledException) when (answer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new AgentError(
                AgentErrorCode.NoAnswer,
                "The Overture app accepted the connection but didn't answer in time. It may be busy; try again, or ask the user to check that Overture is responding.");
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException)
        {
            return null;
        }
    }
}
