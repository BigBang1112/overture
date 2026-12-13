using Overture.Contracts.Ipc.Worker;

namespace Overture.Scripting.Api;

/// <summary>The response an <c>OnResponse</c> rule is handling, before Overture returns it to the client.</summary>
public sealed class Response : Message
{
    /// <param name="body">The original body, read from the body file when it was not sent inline.</param>
    /// <param name="bodyLimit">The largest body the rule can set, in bytes.</param>
    internal Response(RuleResponse response, byte[]? body, int bodyLimit)
        : base(response.Headers, body, bodyLimit)
    {
        Method = response.Method;
        Url = new Uri(response.Url);
        StatusCode = response.StatusCode;
    }

    /// <summary>The method of the request this response answers.</summary>
    public string Method { get; }

    /// <summary>The URL of the request this response answers.</summary>
    public Uri Url { get; }

    public int StatusCode { get; }
}
