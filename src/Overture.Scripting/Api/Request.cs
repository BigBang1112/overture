using Overture.Contracts.Ipc.Worker;

namespace Overture.Scripting.Api;

/// <summary>The request an <c>OnRequest</c> rule is handling, before Overture forwards it.</summary>
public sealed class Request
{
    internal Request(RuleRequest request)
    {
        Method = request.Method;
        Url = new Uri(request.Url);
        Headers = new Headers(request.Headers);
    }

    public string Method { get; }

    /// <summary>The absolute URL, with the scheme the client used.</summary>
    public Uri Url { get; }

    /// <summary>
    /// The request's header fields. Rules cannot change fields that frame or route the message, such as
    /// <c>Host</c>, <c>Content-Length</c>, <c>Transfer-Encoding</c> and <c>Connection</c>.
    /// </summary>
    public Headers Headers { get; }
}
