using System.IO.Pipes;
using System.Text.Json;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc;

namespace Overture.Desktop.Agents;

/// <summary>
/// Listens for the <c>overture mcp</c> helper on a pipe only the current user can open. Each connection brings a
/// hello and one request; the desktop answers and closes it. The pipe work stays off the UI thread, which only the
/// handler uses, so the pipe closes even after the UI thread has stopped.
/// </summary>
/// <param name="pipeName">The pipe to listen on; see <see cref="AgentPipe.NameFor"/>.</param>
internal sealed class AgentEndpoint(
    string pipeName, Func<AgentRequest, CancellationToken, Task<AgentReply>> handle, ILogger logger)
{
    /// <summary>How long one connection may take, so a helper that stops responding can't hold it open.</summary>
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(30);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe(pipeName);
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                // The connection now belongs to ServeAsync, which closes it.
                ServeAsync(pipe, cancellationToken).Forget(logger);
                pipe = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Creating the pipe fails for good, such as when another program holds the name.
                DesktopLog.AgentEndpointFailed(logger, exception.GetType().FullName);
                return;
            }
            finally
            {
                // Only a pipe that didn't connect, which has nothing to flush.
                pipe?.Dispose();
            }
        }
    }

    private static NamedPipeServerStream CreatePipe(string name)
    {
        return new NamedPipeServerStream(
            name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ExchangeTimeout);
            var token = timeout.Token;
            try
            {
                if (await AgentChannel.ReadRequestAsync(pipe, token).ConfigureAwait(false) is not AgentHello hello)
                {
                    return;
                }

                if (hello.ProtocolVersion != AgentPipe.ProtocolVersion)
                {
                    await AgentChannel.WriteReplyAsync(
                        pipe,
                        new AgentError(
                            AgentErrorCode.VersionMismatch,
                            $"This overture helper speaks version {hello.ProtocolVersion} of the agent channel, but the running Overture app speaks version {AgentPipe.ProtocolVersion}. Use the helper that comes with the app."),
                        token).ConfigureAwait(false);
                    return;
                }

                await AgentChannel.WriteReplyAsync(pipe, new AgentWelcome(AgentPipe.ProtocolVersion), token).ConfigureAwait(false);
                var request = await AgentChannel.ReadRequestAsync(pipe, token).ConfigureAwait(false);
                if (request is null)
                {
                    return;
                }

                // A wait for a capture takes as long as the agent asked, on top of the usual time.
                timeout.CancelAfter(ExchangeTimeout + AgentPipe.ExtraAnswerTime(request));

                var reply = await handle(request, token).ConfigureAwait(false);
                await AgentChannel.WriteReplyAsync(pipe, reply, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or InvalidDataException or JsonException or NotSupportedException ||
                (exception is OperationCanceledException && token.IsCancellationRequested))
            {
                DesktopLog.AgentExchangeFailed(logger, exception.GetType().FullName);
            }
        }
    }
}
