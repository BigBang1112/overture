using System.IO.Pipelines;
using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Proxy.Http;
using Overture.Proxy.Rules;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class RuleApplicationTests
{
    private const string Post = "POST /items HTTP/1.1\r\nHost: example.test\r\nContent-Length: 3\r\n\r\n";
    private const int Limit = 1024;
    private static readonly HeaderEdit SetDebug = new(HeaderEditKind.Set, "X-Debug", "1");
    private static readonly HeaderEdit SetLength = new(HeaderEditKind.Set, "Content-Length", "9");
    private readonly string _folder = TestEnvironment.CreateDataDirectory();

    [Test]
    [Arguments("GET / HTTP/1.1\r\nHost: a\r\n\r\n", true)]
    [Arguments("POST / HTTP/1.1\r\nHost: a\r\nContent-Length: 1024\r\n\r\n", true)]
    [Arguments("POST / HTTP/1.1\r\nHost: a\r\nContent-Length: 1025\r\n\r\n", false)]
    [Arguments("POST / HTTP/1.1\r\nHost: a\r\nTransfer-Encoding: chunked\r\n\r\n", false)]
    [Arguments("POST / HTTP/1.1\r\nHost: a\r\nContent-Length: 3\r\nExpect: 100-continue\r\n\r\n", false)]
    public async Task OffersRequestBody_Request_OffersOnlyBodiesKnownToFitThatArriveUnasked(
        string head, bool expected, CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(head, cancellationToken);

        // Act
        var offered = RuleApplication.OffersRequestBody(wire, Limit);

        // Assert
        await Assert.That(offered).IsEqualTo(expected);
    }

    [Test]
    [Arguments("GET", "HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\n", true)]
    [Arguments("HEAD", "HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\n", false)]
    [Arguments("GET", "HTTP/1.1 204 No Content\r\n\r\n", false)]
    [Arguments("GET", "HTTP/1.1 304 Not Modified\r\n\r\n", false)]
    [Arguments("GET", "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n", false)]
    [Arguments("GET", "HTTP/1.1 200 OK\r\nContent-Length: 1025\r\n\r\n", false)]
    [Arguments("GET", "HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n", false)]
    public async Task OffersResponseBody_Response_OffersOnlyBodiesOfKnownLengthWithinTheLimit(
        string method, string head, bool expected, CancellationToken cancellationToken)
    {
        // Arrange
        var response = HttpResponseHead.Parse(await ReadHeadAsync(head, cancellationToken));

        // Act
        var offered = RuleApplication.OffersResponseBody(method, response, response.BodyLength(method), Limit);

        // Assert
        await Assert.That(offered).IsEqualTo(expected);
    }

    [Test]
    public async Task Apply_RuleChangedNothing_ForwardsTheOriginalAndRecordsTheOffer(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        using var body = await OfferAsync("abc", cancellationToken);

        // Act
        var (forwarded, run) = RuleApplication.Apply(wire, body, Limit, Result([]), "request");

        // Assert
        await Assert.That(forwarded).IsSameReferenceAs(wire);
        await Assert.That(run.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(run.BodyOffered).IsTrue();
        await Assert.That(run.BodyLimit).IsEqualTo(Limit);
    }

    [Test]
    public async Task Apply_FailedRun_IgnoresItsEditsAndBody(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        using var body = await OfferAsync("abc", cancellationToken);
        var result = Result([SetDebug], "xyz"u8.ToArray()) with
        {
            Run = new CapturedRuleRun(1, RuleOutcome.Failed, [SetDebug], "boom")
        };

        // Act
        var (forwarded, run) = RuleApplication.Apply(wire, body, Limit, result, "request");

        // Assert
        await Assert.That(forwarded).IsSameReferenceAs(wire);
        await Assert.That(run.Outcome).IsEqualTo(RuleOutcome.Failed);
        await Assert.That(await ForwardedAsync(body, cancellationToken)).IsEqualTo("abc");
    }

    [Test]
    public async Task Apply_EditsAndInlineBody_ForwardsBothWithTheNewLength(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        using var body = await OfferAsync("abc", cancellationToken);

        // Act
        var (forwarded, run) = RuleApplication.Apply(wire, body, Limit, Result([SetDebug], "hello"u8.ToArray()), "request");

        // Assert
        await Assert.That(forwarded.CaptureHeaders()).Contains(new CapturedHeader("X-Debug", "1"));
        await Assert.That(forwarded.ContentLength).IsEqualTo(5);
        await Assert.That(run.ReplacedBodyLength).IsEqualTo(5);
        await Assert.That(await ForwardedAsync(body, cancellationToken)).IsEqualTo("hello");
    }

    [Test]
    public async Task Apply_ReplacementFile_TheBodyForwardsItAndDeletesItWhenDisposed(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        var body = await OfferAsync("abc", cancellationToken);
        var (file, path) = await ReplacementAsync("from a file", cancellationToken);

        // Act
        var (forwarded, run) = RuleApplication.Apply(wire, body, Limit, Result([], file: file), "request");
        var sent = await ForwardedAsync(body, cancellationToken);
        var keptUntilSent = File.Exists(path);
        body.Dispose();

        // Assert
        await Assert.That(forwarded.ContentLength).IsEqualTo(11);
        await Assert.That(run.ReplacedBodyLength).IsEqualTo(11);
        await Assert.That(sent).IsEqualTo("from a file");
        await Assert.That(keptUntilSent).IsTrue();
        await Assert.That(File.Exists(path)).IsFalse();
    }

    [Test]
    public async Task Apply_ReplacementOfABodyNotOffered_ForwardsTheOriginal(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);

        // Act
        var (forwarded, run) = RuleApplication.Apply(wire, null, Limit, Result([SetDebug], "x"u8.ToArray()), "request");

        // Assert
        await Assert.That(forwarded).IsSameReferenceAs(wire);
        await Assert.That(run.Outcome).IsEqualTo(RuleOutcome.InvalidEdit);
        await Assert.That(run.BodyOffered).IsFalse();
        await Assert.That(run.Error).Contains("did not offer");
    }

    [Test]
    public async Task Apply_ReplacementOverTheLimit_ForwardsTheOriginalBody(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        using var body = await OfferAsync("abc", cancellationToken);

        // Act
        var (forwarded, run) = RuleApplication.Apply(wire, body, 4, Result([], "hello"u8.ToArray()), "response");

        // Assert
        await Assert.That(forwarded).IsSameReferenceAs(wire);
        await Assert.That(run.Outcome).IsEqualTo(RuleOutcome.InvalidEdit);
        await Assert.That(run.Error).EndsWith("the original response was forwarded.");
        await Assert.That(await ForwardedAsync(body, cancellationToken)).IsEqualTo("abc");
    }

    [Test]
    public async Task Apply_ProtectedFieldEdit_DeletesTheUnusedReplacementFile(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        using var body = await OfferAsync("abc", cancellationToken);
        var (file, path) = await ReplacementAsync("unused", cancellationToken);

        // Act
        var (forwarded, run) = RuleApplication.Apply(wire, body, Limit, Result([SetDebug, SetLength], file: file), "request");

        // Assert
        await Assert.That(forwarded).IsSameReferenceAs(wire);
        await Assert.That(run.Outcome).IsEqualTo(RuleOutcome.InvalidEdit);
        await Assert.That(run.Error).Contains("Content-Length");
        await Assert.That(File.Exists(path)).IsFalse();
        await Assert.That(await ForwardedAsync(body, cancellationToken)).IsEqualTo("abc");
    }

    [Test]
    public async Task Apply_InlineBodyAndFile_ForwardsTheOriginalAndDeletesTheFile(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        using var body = await OfferAsync("abc", cancellationToken);
        var (file, path) = await ReplacementAsync("two", cancellationToken);

        // Act
        var (forwarded, run) = RuleApplication.Apply(wire, body, Limit, Result([], "one"u8.ToArray(), file), "request");

        // Assert
        await Assert.That(forwarded).IsSameReferenceAs(wire);
        await Assert.That(run.Error).Contains("two replacement bodies");
        await Assert.That(File.Exists(path)).IsFalse();
    }

    [Test]
    public async Task CheckAnswer_ValidAnswer_AppliesTheRequestEditsForTheCapture(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        var answer = new RuleAnswer(201, [new CapturedHeader("Content-Type", "text/plain")]);

        // Act
        var (request, run) = RuleApplication.CheckAnswer(
            wire, null, Limit, Result([SetDebug], "made"u8.ToArray()) with { Answer = answer });

        // Assert
        await Assert.That(request!.CaptureHeaders()).Contains(new CapturedHeader("X-Debug", "1"));
        await Assert.That(run.Outcome).IsEqualTo(RuleOutcome.Applied);
        await Assert.That(run.AnsweredWith).IsEqualTo(201);
    }

    [Test]
    [Arguments(101, 0, "not a final status code")]
    [Arguments(199, 0, "not a final status code")]
    [Arguments(600, 0, "not a final status code")]
    [Arguments(204, 2, "can't have a body")]
    [Arguments(304, 2, "can't have a body")]
    [Arguments(200, Limit + 1, "exceeds")]
    public async Task CheckAnswer_AnswerHttpCannotCarry_SendsTheOriginalRequest(
        int status, int bodyLength, string reason, CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        var result = Result([SetDebug], new byte[bodyLength]) with { Answer = new RuleAnswer(status, []) };

        // Act
        var (request, run) = RuleApplication.CheckAnswer(wire, null, Limit, result);

        // Assert
        await Assert.That(request).IsNull();
        await Assert.That(run.Outcome).IsEqualTo(RuleOutcome.InvalidEdit);
        await Assert.That(run.AnsweredWith).IsNull();
        await Assert.That(run.Error).Contains(reason);
        await Assert.That(run.Error).EndsWith("the original request was sent to the server.");
    }

    [Test]
    public async Task CheckAnswer_AnswerSetsAManagedField_SendsTheOriginalRequest(CancellationToken cancellationToken)
    {
        // Arrange
        var wire = await ReadHeadAsync(Post, cancellationToken);
        var answer = new RuleAnswer(200, [new CapturedHeader("Transfer-Encoding", "chunked")]);

        // Act
        var (request, run) = RuleApplication.CheckAnswer(wire, null, Limit, Result([]) with { Answer = answer });

        // Assert
        await Assert.That(request).IsNull();
        await Assert.That(run.Error).Contains("Transfer-Encoding");
    }

    private static RuleResult Result(IReadOnlyList<HeaderEdit> edits, byte[]? body = null, ReplacementFile? file = null)
    {
        return new RuleResult(new CapturedRuleRun(1, RuleOutcome.Applied, edits, null), body, file);
    }

    private static async Task<HttpWireHead> ReadHeadAsync(string text, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(text));
        var input = HttpPipe.Open(stream);
        try
        {
            return await HttpWireHead.ReadAsync(input, cancellationToken)
                ?? throw new InvalidOperationException("The test head was empty.");
        }
        finally
        {
            await input.CompleteAsync();
        }
    }

    private async Task<RuleBody> OfferAsync(string text, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var body = RuleBody.TryCreate(bytes.Length, _folder, Limit, out _)
            ?? throw new InvalidOperationException("The test body could not be created.");
        await body.ReadAsync(PipeReader.Create(new MemoryStream(bytes)), cancellationToken);
        return body;
    }

    private async Task<(ReplacementFile File, string Path)> ReplacementAsync(string text, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".body");
        var bytes = Encoding.UTF8.GetBytes(text);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        return (ReplacementFile.TryOpen(path, bytes.Length) ?? throw new InvalidOperationException("No replacement."), path);
    }

    private static async Task<string> ForwardedAsync(RuleBody body, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        await body.WriteToAsync(output, null, cancellationToken);
        return Encoding.UTF8.GetString(output.ToArray());
    }
}
