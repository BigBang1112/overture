using Overture.Contracts.Captures;

namespace Overture.Desktop.Sharing;

/// <summary>A capture's URL, headers, and bodies with secrets replaced, and a report of what was replaced.</summary>
internal sealed record RedactedCapture(
    string Url,
    IReadOnlyList<CapturedHeader> RequestHeaders,
    IReadOnlyList<CapturedHeader> ResponseHeaders,
    RedactedBody RequestBody,
    RedactedBody ResponseBody,
    string? Failure,
    RedactionReport Report);
