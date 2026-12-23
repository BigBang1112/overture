using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;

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

    /// <summary>The response the rule gave with <see cref="Respond(int, IEnumerable{KeyValuePair{string, string}}?, string?)"/>, if any.</summary>
    internal RuleAnswer? Answer { get; private set; }

    /// <summary>The body of <see cref="Answer"/>.</summary>
    internal byte[] AnswerBody { get; private set; } = [];

    /// <summary>
    /// Answers the request with this response instead of forwarding it, so it never reaches the server: for fake
    /// endpoints, testing error handling, or working while an API is down. A text body is sent as UTF-8, as
    /// <c>text/plain</c> unless <paramref name="headers"/> set <c>Content-Type</c>. Overture sets
    /// <c>Content-Length</c>; the header fields Overture manages, such as <c>Connection</c>, can't be set.
    /// <c>OnResponse</c> doesn't run for the answer. Calling it again replaces the earlier answer.
    /// </summary>
    /// <param name="statusCode">A final status code, from 200 to 599.</param>
    /// <param name="headers">Header fields, such as a dictionary or a list of pairs for repeated names.</param>
    /// <param name="body">The body as text; <see langword="null"/> for none.</param>
    public void Respond(int statusCode, IEnumerable<KeyValuePair<string, string>>? headers = null, string? body = null)
    {
        var fields = headers?.ToList() ?? [];
        if (body is not null && !fields.Exists(field => string.Equals(field.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            fields.Add(KeyValuePair.Create("Content-Type", "text/plain; charset=utf-8"));
        }

        Respond(statusCode, fields, body is null ? null : Encoding.UTF8.GetBytes(body));
    }

    /// <summary>Answers the request with a body of bytes, like the overload that takes text, without adding a Content-Type.</summary>
    /// <param name="statusCode">A final status code, from 200 to 599.</param>
    /// <param name="headers">Header fields, such as a dictionary or a list of pairs for repeated names.</param>
    /// <param name="body">The body; <see langword="null"/> for none.</param>
    public void Respond(int statusCode, IEnumerable<KeyValuePair<string, string>>? headers, byte[]? body)
    {
        if (statusCode is < 200 or > 599)
        {
            throw new ArgumentOutOfRangeException(
                nameof(statusCode), statusCode, "Answer with a final status code, from 200 to 599.");
        }

        body ??= [];
        if (body.Length > 0 && statusCode is 204 or 304)
        {
            throw new ArgumentException($"A {statusCode} response can't have a body.", nameof(body));
        }

        if (body.Length > BodyLimit)
        {
            throw new ArgumentException(
                $"Rules can answer with bodies of up to {RuleLimits.Describe(BodyLimit)}. Raise the body limit in " +
                "the Rules workspace for larger ones.", nameof(body));
        }

        var fields = new List<CapturedHeader>();
        foreach (var (name, value) in headers ?? [])
        {
            if (string.IsNullOrEmpty(name) || value is null)
            {
                throw new ArgumentException("Each header field needs a name and a value.", nameof(headers));
            }

            fields.Add(new CapturedHeader(name, value));
        }

        Answer = new RuleAnswer(statusCode, fields);
        AnswerBody = body;
    }
}
