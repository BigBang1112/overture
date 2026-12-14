using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Proxy;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ProxyConnectionTests
{
    private readonly ProxyConnection _connection = new();
    private readonly List<ProxyCommand> _sent = [];

    [Test]
    public async Task SendAsync_NoProxyAttached_ReturnsFalse()
    {
        // Arrange
        _connection.Attach(SendAsync, CancellationToken.None);
        _connection.Detach();

        // Act
        var sent = await _connection.SendAsync(new SetRecording(false));

        // Assert
        await Assert.That(sent).IsFalse();
        await Assert.That(_sent).IsEmpty();
        await Assert.That(_connection.IsConnected).IsFalse();
    }

    [Test]
    public async Task SendAsync_ProxyAttached_SendsAndReturnsTrue()
    {
        // Arrange
        _connection.Attach(SendAsync, CancellationToken.None);

        // Act
        var sent = await _connection.SendAsync(new SetRecording(false));

        // Assert
        await Assert.That(sent).IsTrue();
        await Assert.That(_sent).IsEquivalentTo(new ProxyCommand[] { new SetRecording(false) });
    }

    [Test]
    public async Task SendAsync_ChannelFails_ReturnsFalse()
    {
        // Arrange
        _connection.Attach((_, _) => Task.FromException(new IOException("The pipe is broken.")), CancellationToken.None);

        // Act
        var sent = await _connection.SendAsync(new SetRecording(true));

        // Assert
        await Assert.That(sent).IsFalse();
    }

    [Test]
    public async Task SendAsync_ProxyStopping_ReturnsFalse()
    {
        // Arrange
        using var lifetime = new CancellationTokenSource();
        _connection.Attach((_, cancellationToken) => Task.FromCanceled(cancellationToken), lifetime.Token);
        await lifetime.CancelAsync();

        // Act
        var sent = await _connection.SendAsync(new SetRecording(true));

        // Assert
        await Assert.That(sent).IsFalse();
    }

    [Test]
    public async Task Receive_EventsOfTwoTypes_CallsOnlyTheMatchingHandlers()
    {
        // Arrange
        var recordings = new List<bool>();
        var failures = new List<int>();
        _connection.On<RecordingChanged>(changed => recordings.Add(changed.IsRecording));
        _connection.On<RecordingChanged>(changed => recordings.Add(!changed.IsRecording));
        _connection.On<ListenFailed>(failed => failures.Add(failed.Port));

        // Act
        _connection.Receive(new RecordingChanged(true));
        _connection.Receive(new CapturesDropped(3));

        // Assert
        await Assert.That(recordings).IsEquivalentTo(new[] { true, false });
        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task Detach_CalledTwice_ReportsTheDisconnectOnce()
    {
        // Arrange
        using var lifetime = new CancellationTokenSource();
        var events = new List<string>();
        _connection.Connected += (_, _) => events.Add($"connected {_connection.IsConnected}");
        _connection.Disconnected += (_, _) => events.Add($"disconnected {_connection.IsConnected}");
        _connection.Attach(SendAsync, lifetime.Token);

        // Act
        _connection.Detach();
        _connection.Detach();

        // Assert
        await Assert.That(events).IsEquivalentTo(new[] { "connected True", "disconnected False" });
        await Assert.That(_connection.Lifetime).IsEqualTo(CancellationToken.None);
    }

    private Task SendAsync(ProxyCommand command, CancellationToken cancellationToken)
    {
        _sent.Add(command);
        return Task.CompletedTask;
    }
}
