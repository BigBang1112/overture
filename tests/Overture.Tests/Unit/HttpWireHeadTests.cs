using System.Text;
using Overture.Proxy.Http;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class HttpWireHeadTests
{
    [Test]
    [Arguments("Content-Length: 4\r\nContent-Length: 4\r\n")]
    [Arguments("Content-Length: 4\r\nTransfer-Encoding: chunked\r\n")]
    [Arguments("Connection: Content-Length\r\nContent-Length: 4\r\n")]
    public async Task ReadAsync_AmbiguousBodyFraming_RejectsHead(string headers, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("POST / HTTP/1.1\r\n" + headers + "\r\n"));
        var input = HttpPipe.Open(stream);

        try
        {
            await Assert.That(() => HttpWireHead.ReadAsync(input, cancellationToken)).Throws<HttpWireException>();
        }
        finally
        {
            await input.CompleteAsync();
        }
    }
}
