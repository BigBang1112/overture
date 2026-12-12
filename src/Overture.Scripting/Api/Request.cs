using Overture.Contracts.Ipc.Worker;

namespace Overture.Scripting.Api;

/// <summary>The request an <c>OnRequest</c> rule is handling, before Overture forwards it.</summary>
public sealed class Request : Message
{
    internal Request(RuleRequest request)
        : base(request.Headers, request.Body)
    {
        Method = request.Method;
        Url = new Uri(request.Url);
    }

    public string Method { get; }

    /// <summary>The absolute URL, with the scheme the client used.</summary>
    public Uri Url { get; }
}
