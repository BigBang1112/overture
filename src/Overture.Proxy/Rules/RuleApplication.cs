using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Proxy.Http;

namespace Overture.Proxy.Rules;

/// <summary>
/// Which bodies rules are offered, and how a rule's result turns into the message the proxy forwards: every edit,
/// replacement body and answer is checked first, and if any of it can't apply, none of it does.
/// </summary>
internal static class RuleApplication
{
    /// <summary>Whether rules get the request body: one with a Content-Length within the limit, or none at all.</summary>
    public static bool OffersRequestBody(HttpWireHead wire, int limit)
    {
        // A client that expects 100 Continue waits before sending the body, so buffering it would stall the request.
        return !wire.IsChunked && (wire.ContentLength is null || wire.ContentLength <= limit) && !wire.Values("Expect").Any();
    }

    /// <summary>Whether rules get the response body, by the same measure as request bodies.</summary>
    public static bool OffersResponseBody(string method, HttpResponseHead response, long? length, int limit)
    {
        return method != "HEAD" && response.StatusCode is not (204 or 304) && !response.Wire.IsChunked &&
            length <= limit;
    }

    /// <summary>
    /// Applies a rule's edits and body, or keeps the original message if they can't all apply. The body, if any, is
    /// replaced only when everything applies; a replacement file that isn't used is deleted.
    /// </summary>
    /// <param name="body">The buffered original body, or <see langword="null"/> if rules were not offered it.</param>
    /// <param name="limit">The body limit when the body was offered or not.</param>
    public static (HttpWireHead Wire, CapturedRuleRun Run) Apply(
        HttpWireHead wire, RuleBody? body, int limit, RuleResult result, string message)
    {
        var file = result.File;
        try
        {
            var run = result.Run with { BodyOffered = body is not null, BodyLimit = limit };
            var replacementLength = result.ReplacementLength;
            if (run.Outcome != RuleOutcome.Applied || (run.Edits.Count == 0 && replacementLength is null))
            {
                return (wire, run);
            }

            HttpWireHead edited;
            try
            {
                if (replacementLength is not null && body is null)
                {
                    throw new HttpWireException("The rule replaced a body that Overture did not offer to it.");
                }

                if (result.Body is not null && file is not null)
                {
                    throw new HttpWireException("The rules worker returned two replacement bodies.");
                }

                if (replacementLength > limit)
                {
                    throw new HttpWireException($"The replacement body exceeds {RuleLimits.Describe(limit)}.");
                }

                edited = wire.WithEdits(run.Edits, replacementLength);
            }
            catch (HttpWireException exception)
            {
                return (wire, run with
                {
                    Outcome = RuleOutcome.InvalidEdit,
                    Error = $"{exception.Message} None of the rule's changes were applied, and the original {message} was forwarded."
                });
            }

            if (result.Body is { } replacement)
            {
                body!.Replace(replacement);
            }
            else if (file is not null)
            {
                body!.Replace(file);
                // The body owns it now.
                file = null;
            }

            return (edited, run with { ReplacedBodyLength = replacementLength });
        }
        finally
        {
            file?.Dispose();
        }
    }

    /// <summary>
    /// Checks a rule's answer and its edits to the request, which the capture shows. Returns the edited request, or
    /// null and a run that says why none of it applies, so the original request is forwarded.
    /// </summary>
    public static (HttpWireHead? Request, CapturedRuleRun Run) CheckAnswer(
        HttpWireHead request, RuleBody? body, int limit, RuleResult result)
    {
        var answer = result.Answer!;
        var run = result.Run with { BodyOffered = body is not null, BodyLimit = limit };
        var length = result.ReplacementLength ?? 0;
        try
        {
            if (result.Body is not null && result.File is not null)
            {
                throw new HttpWireException("The rules worker returned two answer bodies.");
            }

            if (answer.StatusCode is < 200 or > 599)
            {
                throw new HttpWireException($"{answer.StatusCode} is not a final status code an answer can have.");
            }

            if (length > 0 && answer.StatusCode is 204 or 304)
            {
                throw new HttpWireException($"A {answer.StatusCode} answer can't have a body.");
            }

            if (length > limit)
            {
                throw new HttpWireException($"The answer's body exceeds {RuleLimits.Describe(limit)}.");
            }

            var edited = request.WithEdits(run.Edits);
            // Checks the answer's head as the largest it can be; AnswerAsync makes it once it knows the connection.
            HttpWireHead.CreateResponse(answer.StatusCode, answer.Headers, length, closes: true);
            return (edited, run with { AnsweredWith = answer.StatusCode });
        }
        catch (HttpWireException exception)
        {
            return (null, run with
            {
                Outcome = RuleOutcome.InvalidEdit,
                Error = $"{exception.Message} None of the rule's changes were applied, and the original request was " +
                    "sent to the server."
            });
        }
    }
}
