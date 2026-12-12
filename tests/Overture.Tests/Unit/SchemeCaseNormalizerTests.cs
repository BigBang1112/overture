using System.Buffers;
using System.Text;
using Overture.Proxy;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class SchemeCaseNormalizerTests
{
    private const string UppercaseGet = "GET HTTP://Example.test:80/Path?Q=A HTTP/1.1\r\nHost: Example.test\r\n\r\n";
    private const string LowercasedGet = "GET http://Example.test:80/Path?Q=A HTTP/1.1\r\nHost: Example.test\r\n\r\n";

    [Test]
    public async Task Process_UppercaseSchemeInRequestLine_LowercasesOnlyTheScheme()
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();

        // Act
        var result = Normalize(normalizer, UppercaseGet);

        // Assert
        await Assert.That(result).IsEqualTo(LowercasedGet);
    }

    [Test]
    public async Task Process_PipelinedSecondRequest_LowercasesItsSchemeToo()
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();

        // Act
        var result = Normalize(normalizer, UppercaseGet + "\r\n" + UppercaseGet.Replace("HTTP://", "HtTpS://", StringComparison.Ordinal));

        // Assert
        await Assert.That(result).IsEqualTo(LowercasedGet + "\r\n" + LowercasedGet.Replace("http://", "https://", StringComparison.Ordinal));
    }

    [Test]
    public async Task Process_RequestLineTextInContentLengthBody_LeavesBodyUntouched()
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();
        const string body = "GET HTTP://inside.body/ HTTP/1.1\r\n\r\n";
        var post = $"POST HTTP://Example.test/ HTTP/1.1\r\ncontent-length: {body.Length}\r\n\r\n{body}";

        // Act
        var result = Normalize(normalizer, post + UppercaseGet);

        // Assert
        await Assert.That(result).IsEqualTo(
            $"POST http://Example.test/ HTTP/1.1\r\ncontent-length: {body.Length}\r\n\r\n{body}" + LowercasedGet);
    }

    [Test]
    public async Task Process_ChunkedBodyContainingRequestLine_LeavesBodyUntouched()
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();
        const string chunk = "GET HTTP://inside.chunk/ HTTP/1.1\r\n\r\n";
        var chunkedBody = $"{chunk.Length:x};name=value\r\n{chunk}\r\n0\r\nTrailer: HTTP://x\r\n\r\n";
        var post = "POST HTTP://Example.test/ HTTP/1.1\r\nTransfer-Encoding: gzip, Chunked\r\n\r\n" + chunkedBody;

        // Act
        var result = Normalize(normalizer, post + UppercaseGet);

        // Assert
        await Assert.That(result).IsEqualTo(
            "POST http://Example.test/ HTTP/1.1\r\nTransfer-Encoding: gzip, Chunked\r\n\r\n" + chunkedBody + LowercasedGet);
    }

    [Test]
    public async Task Process_BytesFedOneAtATime_MatchesContiguousResult()
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();
        var input = $"POST HTTP://a/ HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n3\r\nGET\r\n0\r\n\r\n" +
            $"PUT HTTP://a/ HTTP/1.1\r\nContent-Length: 4\r\n\r\nHTTP{UppercaseGet}";
        var expected = Normalize(new SchemeCaseNormalizer(), input);
        var bytes = Encoding.Latin1.GetBytes(input);

        // Act
        for (var index = 0; index < bytes.Length; index++)
        {
            normalizer.Process(bytes.AsSpan(index, 1));
        }

        // Assert
        await Assert.That(Encoding.Latin1.GetString(bytes)).IsEqualTo(expected);
        await Assert.That(expected).IsEqualTo(
            $"POST http://a/ HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n3\r\nGET\r\n0\r\n\r\n" +
            $"PUT http://a/ HTTP/1.1\r\nContent-Length: 4\r\n\r\nHTTP{LowercasedGet}");
    }

    [Test]
    public async Task Process_BareLineFeedEndings_FollowsFramingLikeCrlf()
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();
        const string body = "GET HTTP://inside.body/ HTTP/1.1\n\n";
        var input =
            $"POST HTTP://a/ HTTP/1.1\nContent-Length: {body.Length}\n\n{body}" +
            "POST HTTP://a/ HTTP/1.1\r\nTransfer-Encoding: chunked\n\r\n4\nHTTP\n0\n\n" +
            "GET HTTP://a/ HTTP/1.1\n\n";

        // Act
        var result = Normalize(normalizer, input);

        // Assert
        await Assert.That(result).IsEqualTo(
            $"POST http://a/ HTTP/1.1\nContent-Length: {body.Length}\n\n{body}" +
            "POST http://a/ HTTP/1.1\r\nTransfer-Encoding: chunked\n\r\n4\nHTTP\n0\n\n" +
            "GET http://a/ HTTP/1.1\n\n");
        await Assert.That(normalizer.State).IsEqualTo(RequestFramingState.Method);
    }

    [Test]
    public async Task Process_ChunkDataNotFollowedByLineEnd_PassesTheRestThrough()
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();
        var input = "POST HTTP://a/ HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n2\r\nHTTP://\r\n0\r\n\r\n" + UppercaseGet;

        // Act
        var result = Normalize(normalizer, input);

        // Assert
        await Assert.That(result).IsEqualTo(input.Replace("POST HTTP://", "POST http://", StringComparison.Ordinal));
        await Assert.That(normalizer.State).IsEqualTo(RequestFramingState.PassThrough);
    }

    [Test]
    [Arguments("GET HTTP://a/ HTTP/1.1\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n")]
    [Arguments("POST HTTP://a/ HTTP/1.1\r\nTransfer-Encoding: gzip\r\n\r\n")]
    [Arguments("POST HTTP://a/ HTTP/1.1\r\nContent-Length: nope\r\n\r\n")]
    public async Task Process_FramingItCannotFollow_PassesTheRestThrough(string head)
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();

        // Act
        var result = Normalize(normalizer, head + UppercaseGet);

        // Assert
        await Assert.That(result).IsEqualTo(head.Replace("HTTP://", "http://", StringComparison.Ordinal) + UppercaseGet);
        await Assert.That(normalizer.State).IsEqualTo(RequestFramingState.PassThrough);
    }

    [Test]
    public async Task Process_ConnectRequest_LeavesTheHostAlone()
    {
        // Arrange
        var normalizer = new SchemeCaseNormalizer();
        const string connect = "CONNECT Example.test:443 HTTP/1.1\r\nHost: Example.test:443\r\n\r\n";

        // Act
        var result = Normalize(normalizer, connect);

        // Assert
        await Assert.That(result).IsEqualTo(connect);
    }

    [Test]
    [Arguments("GET HTTP://a/ HTTP/1.1\r\n", true)]
    [Arguments("POST Https://a/ HTTP/1.1\r\n", true)]
    [Arguments("GET http://a/ HTTP/1.1\r\n", false)]
    [Arguments("GET https://a/ HTTP/1.1\r\n", false)]
    [Arguments("GET / HTTP/1.1\r\n", false)]
    [Arguments("GET FTP://a/ HTTP/1.1\r\n", false)]
    [Arguments("GET HTTPX://a/ HTTP/1.1\r\n", false)]
    public async Task HasNonLowercaseScheme_CompleteRequestLine_ReturnsDecision(string start, bool expected)
    {
        // Arrange
        var buffer = new ReadOnlySequence<byte>(Encoding.ASCII.GetBytes(start));

        // Act
        var decision = SchemeCaseNormalizer.HasNonLowercaseScheme(buffer);

        // Assert
        await Assert.That(decision).IsEqualTo(expected);
    }

    [Test]
    [Arguments("GET")]
    [Arguments("GET HTT")]
    public async Task HasNonLowercaseScheme_IncompleteStart_ReturnsNull(string start)
    {
        // Arrange
        var buffer = new ReadOnlySequence<byte>(Encoding.ASCII.GetBytes(start));

        // Act
        var decision = SchemeCaseNormalizer.HasNonLowercaseScheme(buffer);

        // Assert
        await Assert.That(decision).IsNull();
    }

    private static string Normalize(SchemeCaseNormalizer normalizer, string text)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        normalizer.Process(bytes);
        return Encoding.Latin1.GetString(bytes);
    }
}
