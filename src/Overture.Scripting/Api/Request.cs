using Overture.Contracts.Ipc.Worker;

namespace Overture.Scripting.Api;

/// <summary>The request an <c>OnRequest</c> rule is handling, before Overture forwards it.</summary>
public sealed class Request : Message
{
    /// <param name="body">The original body, read from the body file when it was not sent inline.</param>
    /// <param name="bodyLimit">The largest body the rule can set, in bytes.</param>
    internal Request(RuleRequest request, byte[]? body, int bodyLimit)
        : base(request.Headers, body, bodyLimit)
    {
        Method = request.Method;
        Url = new Uri(request.Url);
    }

    public string Method { get; }

    /// <summary>The absolute URL, with the scheme the client used.</summary>
    public Uri Url { get; }
}
