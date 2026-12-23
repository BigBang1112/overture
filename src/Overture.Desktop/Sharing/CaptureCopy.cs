using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Sharing;

/// <summary>Prepares the Copy menu's text for a capture, reading its bodies from disk.</summary>
internal static class CaptureCopy
{
    private const string NotRedacted = "It isn't redacted, so check it for secrets before sharing.";

    public static CopyText Url(CapturedExchange capture)
    {
        return new CopyText(capture.Url, "Copied the URL.");
    }

    public static async Task<CopyText> RawRequestAsync(CapturedExchange capture, CancellationToken cancellationToken)
    {
        var body = await RequestBodyAsync(capture, cancellationToken);
        return new CopyText(CaptureText.RawRequest(capture, body), Describe("the raw request", body));
    }

    public static async Task<CopyText> RawResponseAsync(CapturedExchange capture, CancellationToken cancellationToken)
    {
        if (capture.StatusCode is null)
        {
            return new CopyText(null, "This request has no response yet.");
        }

        var body = await BodyFormatter.DecodeAsync(
            capture.ResponseBody, capture.ResponseHeaders, BodyFormatter.AutomaticTextLimit, cancellationToken);
        return new CopyText(CaptureText.RawResponse(capture, body), Describe("the raw response", body));
    }

    public static async Task<CopyText> CurlAsync(CapturedExchange capture, CancellationToken cancellationToken)
    {
        if (capture.Kind == CaptureKind.Tunnel)
        {
            return new CopyText(null, "A tunnel has no HTTP request to repeat with curl.");
        }

        var body = await RequestBodyAsync(capture, cancellationToken);
        return new CopyText(CurlCommand.Build(capture, body), Describe("the request as a curl command", body));
    }

    /// <summary>Redacts a capture and writes it as a summary for the preview.</summary>
    public static async Task<(string Text, RedactedCapture Redacted)> SummaryAsync(
        CapturedExchange capture, Redactor redactor, CancellationToken cancellationToken)
    {
        var request = await RequestBodyAsync(capture, cancellationToken);
        var response = await BodyFormatter.DecodeAsync(
            capture.ResponseBody, capture.ResponseHeaders, BodyFormatter.AutomaticTextLimit, cancellationToken);
        var redacted = await Task.Run(() => redactor.Redact(capture, request, response), cancellationToken);
        return (CaptureText.Summary(capture, redacted), redacted);
    }

    private static Task<DecodedBody> RequestBodyAsync(CapturedExchange capture, CancellationToken cancellationToken)
    {
        return BodyFormatter.DecodeAsync(
            capture.RequestBody, capture.RequestHeaders, BodyFormatter.AutomaticTextLimit, cancellationToken);
    }

    private static string Describe(string what, DecodedBody body)
    {
        return body.Text is null && body.Note is not null
            ? $"Copied {what} without its body. {body.Note} {NotRedacted}"
            : $"Copied {what}. {NotRedacted}";
    }
}
