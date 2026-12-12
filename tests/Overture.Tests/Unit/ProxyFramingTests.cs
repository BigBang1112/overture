using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ProxyFramingTests
{
    [Test]
    public async Task SerializeEvent_Capture_WritesCamelCaseNamesEnumNamesAndPlainText()
    {
        // Arrange
        var capture = new CapturedExchange
        {
            Id = 7,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "GET",
            Url = "http://example.test/žluťoučký"
        };

        // Act
        var json = Encoding.UTF8.GetString(ProxyFraming.SerializeEvent(capture));

        // Assert
        await Assert.That(json).StartsWith("{\"type\":\"capture\",");
        await Assert.That(json).Contains("\"kind\":\"Http\"");
        await Assert.That(json).Contains("\"state\":\"Completed\"");
        await Assert.That(json).Contains("\"url\":\"http://example.test/žluťoučký\"");
    }

    [Test]
    public async Task ReadCommandAsync_WrittenCommand_ReturnsEqualCommand()
    {
        // Arrange
        using var stream = new MemoryStream();
        await ProxyFraming.WriteCommandAsync(stream, new SetRecording(false), CancellationToken.None);
        stream.Position = 0;

        // Act
        var command = await ProxyFraming.ReadCommandAsync(stream, CancellationToken.None);

        // Assert
        await Assert.That(command).IsEqualTo(new SetRecording(false));
    }

    [Test]
    public async Task ReadAsync_WrittenWorkerReply_KeepsDerivedTypeAndEnums()
    {
        // Arrange
        using var stream = new MemoryStream();
        WorkerReply reply = new ScriptLoaded(
            3, Succeeded: false, HasRequestRule: false, HasResponseRule: false,
            [new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "CS1002", 1, 9, "; expected")]);
        await ProxyFraming.WriteAsync(stream, reply, CancellationToken.None);
        stream.Position = 0;

        // Act
        var read = await ProxyFraming.ReadAsync<WorkerReply>(stream, CancellationToken.None);

        // Assert
        var loaded = read as ScriptLoaded ?? throw new InvalidOperationException("The reply lost its type.");
        await Assert.That(loaded.Diagnostics.Single().Severity).IsEqualTo(ScriptDiagnosticSeverity.Error);
    }
}
