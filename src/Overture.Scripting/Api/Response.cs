using Overture.Contracts.Ipc.Worker;

namespace Overture.Scripting.Api;

/// <summary>The response an <c>OnResponse</c> rule is handling, before Overture returns it to the client.</summary>
public sealed class Response : Message
{
    internal Response(RuleResponse response)
        : base(response.Headers, response.Body)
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
