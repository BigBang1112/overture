using System.Text;
using Overture.Contracts.Captures;
using Overture.Desktop.Resend;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ResendDraftTests
{
    [Test]
    public async Task LoadAsync_TextBody_MakesItEditableAndLeavesOutManagedHeaders()
    {
        // Arrange
        var body = CapturedBodies.Write("{\"name\":\"Ünïcode\"}"u8.ToArray(), "resend");
        var capture = Capture(
            [new("Host", "example.com"), new("Content-Type", "application/json"), new("Content-Length", "21")],
            body);

        // Act
        var draft = await ResendDraft.LoadAsync(capture, CancellationToken.None);

        // Assert
        await Assert.That(draft.HeadersText).IsEqualTo("Content-Type: application/json");
        await Assert.That(draft.BodyText).IsEqualTo("{\"name\":\"Ünïcode\"}");
        await Assert.That(draft.KeptBody).IsNull();
        await Assert.That(draft.CanSend).IsTrue();
    }

    [Test]
    public async Task LoadAsync_EncodedBody_SendsItAsCaptured()
    {
        // Arrange
        var body = CapturedBodies.Write([0x1f, 0x8b, 0x08], "resend");
        var capture = Capture([new("Content-Encoding", "gzip")], body);

        // Act
        var draft = await ResendDraft.LoadAsync(capture, CancellationToken.None);

        // Assert
        await Assert.That(draft.BodyText).IsNull();
        await Assert.That(draft.KeptBody).IsEqualTo(body);
        await Assert.That(draft.BodyNote).Contains("gzip");
        await Assert.That(draft.CanSend).IsTrue();
    }

    [Test]
    public async Task LoadAsync_BinaryBody_SendsItAsCaptured()
    {
        // Arrange
        var body = CapturedBodies.Write([0xff, 0xfe, 0x00], "resend");
        var capture = Capture([], body);

        // Act
        var draft = await ResendDraft.LoadAsync(capture, CancellationToken.None);

        // Assert
        await Assert.That(draft.BodyText).IsNull();
        await Assert.That(draft.KeptBody).IsEqualTo(body);
        await Assert.That(draft.BodyNote).Contains("UTF-8");
    }

    [Test]
    public async Task LoadAsync_IncompleteBody_CannotBeSent()
    {
        // Arrange
        var body = CapturedBodies.Write(Encoding.UTF8.GetBytes("partial"), "resend");
        var capture = Capture([], body with { IsComplete = false });

        // Act
        var draft = await ResendDraft.LoadAsync(capture, CancellationToken.None);

        // Assert
        await Assert.That(draft.CanSend).IsFalse();
        await Assert.That(draft.BodyNote).Contains("can't be resent");
    }

    [Test]
    public async Task LoadAsync_NoBody_OffersAnEmptyBodyToEdit()
    {
        // Act
        var draft = await ResendDraft.LoadAsync(Capture([], null), CancellationToken.None);

        // Assert
        await Assert.That(draft.BodyText).IsEqualTo(string.Empty);
        await Assert.That(draft.CanSend).IsTrue();
    }

    private static CapturedExchange Capture(IReadOnlyList<CapturedHeader> headers, CapturedBody? body)
    {
        return new CapturedExchange
        {
            Id = 1,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "POST",
            Url = "https://example.com/items",
            RequestHeaders = headers,
            RequestBody = body
        };
    }
}
