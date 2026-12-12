using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using Microsoft.AspNetCore.Connections;
using Overture.Proxy;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class SchemeCaseConnectionTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Test]
    public async Task RunAsync_UppercaseRequest_GivesNextTheLowercasedRequest(CancellationToken cancellationToken)
    {
        // Arrange
        var client = new Pipe();
        var server = new Pipe();
        await using var connection = new DefaultConnectionContext(
            "test", new DuplexPipe(client.Reader, server.Writer), new DuplexPipe(server.Reader, client.Writer));
        await client.Writer.WriteAsync(Encoding.ASCII.GetBytes("GET HTTP://a/ HTTP/1.1\r\nHost: a\r\n\r\n"), cancellationToken);
        await client.Writer.CompleteAsync();
        string? received = null;
        var sawItem = false;

        // Act
        await SchemeCaseConnection.RunAsync(connection, async context =>
        {
            sawItem = context.Items.ContainsKey(SchemeCaseNormalizer.ItemKey);
            received = await ReadAllAsync(context.Transport.Input, cancellationToken);
        }).WaitAsync(Limit, cancellationToken);

        // Assert
        await Assert.That(received).IsEqualTo("GET http://a/ HTTP/1.1\r\nHost: a\r\n\r\n");
        await Assert.That(sawItem).IsTrue();
        await Assert.That(connection.Items.ContainsKey(SchemeCaseNormalizer.ItemKey)).IsFalse();
    }

    [Test]
    public async Task RunAsync_TransportAborted_EndsTheInputNextReads(CancellationToken cancellationToken)
    {
        // Arrange
        var client = new Pipe();
        var server = new Pipe();
        await using var connection = new DefaultConnectionContext(
            "test", new DuplexPipe(client.Reader, server.Writer), new DuplexPipe(server.Reader, client.Writer));
        await client.Writer.WriteAsync(Encoding.ASCII.GetBytes("GET HTTP://a/ HTTP/1.1\r\n"), cancellationToken);
        Exception? observed = null;

        // Act
        var run = SchemeCaseConnection.RunAsync(connection, async context =>
        {
            var first = await context.Transport.Input.ReadAsync(cancellationToken);
            context.Transport.Input.AdvanceTo(first.Buffer.End);

            // Kestrel completes an aborted transport's input with ConnectionAbortedException.
            await client.Writer.CompleteAsync(new ConnectionAbortedException());
            try
            {
                await context.Transport.Input.ReadAsync(cancellationToken);
            }
            catch (ConnectionAbortedException exception)
            {
                observed = exception;
            }
        });
        await run.WaitAsync(Limit, cancellationToken);

        // Assert
        await Assert.That(observed).IsNotNull();
    }

    private static async Task<string> ReadAllAsync(PipeReader input, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        while (true)
        {
            var result = await input.ReadAsync(cancellationToken);
            text.Append(Encoding.ASCII.GetString(result.Buffer.ToArray()));
            input.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted)
            {
                return text.ToString();
            }
        }
    }
}
