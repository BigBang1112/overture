using System.IO.Pipes;
using Overture.Contracts.Agents;
using Overture.Tests.Support;

namespace Overture.Tests.Integration;

[IntegrationTest]
[NotInParallel(DesktopTests.Key)]
public sealed class AgentPipeClientTests
{
    [Test]
    public async Task DesktopThatAcceptsButNeverAnswersReportsNoAnswerInsteadOfHanging(CancellationToken cancellationToken)
    {
        DesktopTests.UseFreshSettings();
        await using var desktop = new NamedPipeServerStream(
            AgentPipe.Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var accepted = desktop.WaitForConnectionAsync(cancellationToken);

        var reply = await AgentPipeClient.SendAsync(
            new GetStatusRequest(), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(500), cancellationToken);

        await accepted;
        await Assert.That(reply).IsTypeOf<AgentError>();
        await Assert.That(((AgentError)reply!).Code).IsEqualTo(AgentErrorCode.NoAnswer);
    }

    [Test]
    public async Task NoDesktopListeningReturnsNull(CancellationToken cancellationToken)
    {
        DesktopTests.UseFreshSettings();

        var reply = await AgentPipeClient.SendAsync(
            new GetStatusRequest(), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(5), cancellationToken);

        await Assert.That(reply).IsNull();
    }
}
