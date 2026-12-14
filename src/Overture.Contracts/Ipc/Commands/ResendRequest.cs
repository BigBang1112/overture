using Overture.Contracts.Captures;

namespace Overture.Contracts.Ipc.Commands;

/// <summary>
/// Sends one HTTP request through the proxy as a client would, so rules run and the exchange is captured, even while
/// recording is paused.
/// </summary>
/// <param name="ResendId">Identifies the capture this request produces, as <see cref="CapturedExchange.ResendId"/>.</param>
/// <param name="Method">The request method.</param>
/// <param name="Url">The absolute http or https URL.</param>
/// <param name="Headers">
/// The request headers. The proxy sets Host, Content-Length, Transfer-Encoding and Connection itself and ignores
/// those given here.
/// </param>
/// <param name="BodyFile">
/// A file in the run's capture folder, under <see cref="BodyFolder"/>, holding the body; the proxy deletes it once
/// sent. Null for no body.
/// </param>
public sealed record ResendRequest(
    long ResendId, string Method, string Url, IReadOnlyList<CapturedHeader> Headers, string? BodyFile) : ProxyCommand
{
    /// <summary>The folder, inside the run's capture folder, for bodies of requests to resend.</summary>
    public const string BodyFolder = "resend";

    /// <summary>The headers the proxy sets itself, which a resent request can't choose.</summary>
    public static IReadOnlyList<string> ManagedHeaders { get; } =
        ["Host", "Content-Length", "Transfer-Encoding", "Connection", "Proxy-Connection", "Keep-Alive"];

    public static bool IsManaged(string name)
    {
        return ManagedHeaders.Any(managed => string.Equals(managed, name, StringComparison.OrdinalIgnoreCase));
    }
}
