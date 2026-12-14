using System.IO.Pipes;
using Overture.Contracts;
using Overture.Contracts.Agents;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

/// <summary>Each test has a data folder of its own, and so a pipe of its own.</summary>
[IntegrationTest]
public sealed class AgentPipeClientTests
{
    private readonly string _pipeName = AgentPipe.NameFor(new DataFolder(TestEnvironment.CreateDataDirectory()));

    [Test]
    public async Task DesktopThatAcceptsButNeverAnswersReportsNoAnswerInsteadOfHanging(CancellationToken cancellationToken)
    {
        await using var desktop = new NamedPipeServerStream(
            _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var accepted = desktop.WaitForConnectionAsync(cancellationToken);

        var reply = await AgentPipeClient.SendAsync(
            _pipeName, new GetStatusRequest(), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(500), cancellationToken);

        await accepted;
        await Assert.That(reply).IsTypeOf<AgentError>();
        await Assert.That(((AgentError)reply!).Code).IsEqualTo(AgentErrorCode.NoAnswer);
    }

    [Test]
    public async Task NoDesktopListeningReturnsNull(CancellationToken cancellationToken)
    {
        var reply = await AgentPipeClient.SendAsync(
            _pipeName, new GetStatusRequest(), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(5), cancellationToken);

        await Assert.That(reply).IsNull();
    }
}
