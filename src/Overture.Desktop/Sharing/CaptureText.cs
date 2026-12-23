using System.Text;
using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Sharing;

/// <summary>Writes captures as text to copy: raw HTTP messages, and a redacted summary for chats and bug reports.</summary>
internal static class CaptureText
{
    public static string RawRequest(CapturedExchange capture, DecodedBody body)
    {
        return Message(InspectorViewModel.RequestLine(capture), capture.RequestHeaders, body.Text);
    }

    /// <summary>The raw response, or null before the response arrives.</summary>
    public static string? RawResponse(CapturedExchange capture, DecodedBody body)
    {
        return capture.StatusCode is null
            ? null
            : Message(InspectorViewModel.StatusLine(capture), capture.ResponseHeaders, body.Text);
    }

    /// <summary>
    /// A Markdown summary of a redacted capture: the outcome, then the request and response as HTTP messages.
    /// </summary>
    public static string Summary(CapturedExchange capture, RedactedCapture redacted)
    {
        var text = new StringBuilder();
        text.Append(capture.Method).Append(' ').Append(redacted.Url).Append('\n');
        text.Append("Status: ").Append(Status(capture, redacted)).Append('\n');
        if (capture.TunnelReason is not null)
        {
            text.Append("Tunneled: ").Append(capture.TunnelReason).Append('\n');
        }

        var requestLine = $"{capture.Method} {redacted.Url} HTTP/1.1";
        AppendMessage(text, requestLine, redacted.RequestHeaders, redacted.RequestBody, "Request body");
        if (capture.StatusCode is not null)
        {
            AppendMessage(
                text, InspectorViewModel.StatusLine(capture), redacted.ResponseHeaders, redacted.ResponseBody, "Response body");
        }

        return text.ToString();
    }

    private static string Status(CapturedExchange capture, RedactedCapture redacted)
    {
        var duration = capture.Timings.TotalMilliseconds is not null ? " · " + InspectorViewModel.FormatDuration(capture.Timings.TotalMilliseconds.Value) : string.Empty;
        if (capture.State == CaptureState.Failed)
        {
            return "Failed" + (redacted.Failure is not null ? ": " + redacted.Failure : string.Empty) + duration;
        }

        if (capture.StatusCode is null)
        {
            return "No response yet";
        }

        var status = InspectorViewModel.StatusLine(capture)["HTTP/1.1 ".Length..];
        return capture.State == CaptureState.InProgress ? $"{status} · in progress" : status + duration;
    }

    private static string Message(string startLine, IReadOnlyList<CapturedHeader> headers, string? body)
    {
        var text = new StringBuilder();
        AppendHead(text, startLine, headers);
        if (body is { Length: > 0 })
        {
            text.Append('\n').Append(body);
        }

        return text.ToString();
    }

    private static void AppendHead(StringBuilder text, string startLine, IReadOnlyList<CapturedHeader> headers)
    {
        text.Append(startLine).Append('\n');
        foreach (var header in headers)
        {
            text.Append(header.Name).Append(": ").Append(header.Value).Append('\n');
        }
    }

    private static void AppendMessage(
        StringBuilder text, string startLine, IReadOnlyList<CapturedHeader> headers, RedactedBody body, string label)
    {
        var message = new StringBuilder();
        AppendHead(message, startLine, headers);
        if (body.Text is { Length: > 0 } bodyText)
        {
            message.Append('\n').Append(bodyText);
            if (bodyText[^1] != '\n')
            {
                message.Append('\n');
            }
        }

        // A fence longer than any run of backticks in the message, so a body can't end the block early.
        var fence = new string('`', Math.Max(3, LongestBacktickRun(message) + 1));
        text.Append('\n').Append(fence).Append("http\n").Append(message).Append(fence).Append('\n');

        if (body.Text is null && body.Note is not null)
        {
            text.Append(label).Append(" not included. ").Append(body.Note).Append('\n');
            return;
        }

        if (body.IsTruncated)
        {
            text.Append(label).Append(" cut at ").Append(BodyFormatter.FormatSize(Redactor.SharedBodyLength)).Append(".\n");
        }

        if (body.Note is not null)
        {
            text.Append(label).Append(": ").Append(body.Note).Append('\n');
        }
    }

    private static int LongestBacktickRun(StringBuilder text)
    {
        var longest = 0;
        var run = 0;
        foreach (var chunk in text.GetChunks())
        {
            foreach (var character in chunk.Span)
            {
                run = character == '`' ? run + 1 : 0;
                longest = Math.Max(longest, run);
            }
        }

        return longest;
    }
}
