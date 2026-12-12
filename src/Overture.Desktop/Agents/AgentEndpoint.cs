using System.IO.Pipes;
using System.Text.Json;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc;

namespace Overture.Desktop.Agents;

/// <summary>
/// Listens for the <c>overture mcp</c> helper on a pipe only the current user can open. Each connection brings a
/// hello and one request; the desktop answers and closes it.
/// </summary>
internal sealed class AgentEndpoint(Func<AgentRequest, CancellationToken, Task<AgentReply>> handle, ILogger logger)
{
    /// <summary>How long one connection may take, so a helper that stops responding can't hold it open.</summary>
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(30);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var name = AgentPipe.Name;
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe(name);
                await pipe.WaitForConnectionAsync(cancellationToken);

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
        await using (pipe)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ExchangeTimeout);
            var token = timeout.Token;
            try
            {
                if (await ProxyFraming.ReadAsync<AgentRequest>(pipe, token) is not AgentHello hello)
                {
                    return;
                }

                if (hello.ProtocolVersion != AgentPipe.ProtocolVersion)
                {
                    await ProxyFraming.WriteAsync<AgentReply>(
                        pipe,
                        new AgentError(
                            AgentErrorCode.VersionMismatch,
                            $"This overture helper speaks version {hello.ProtocolVersion} of the agent channel, but the running Overture app speaks version {AgentPipe.ProtocolVersion}. Use the helper that comes with the app."),
                        token);
                    return;
                }

                await ProxyFraming.WriteAsync<AgentReply>(pipe, new AgentWelcome(AgentPipe.ProtocolVersion), token);
                if (await ProxyFraming.ReadAsync<AgentRequest>(pipe, token) is not { } request)
                {
                    return;
                }

                var reply = await handle(request, token);
                await ProxyFraming.WriteAsync(pipe, reply, token);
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
