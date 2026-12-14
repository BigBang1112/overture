using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Capture;

/// <summary>Looks for text in a capture's bodies on disk, decoded as the inspector shows them.</summary>
internal static class BodySearch
{
    /// <summary>Bodies larger than this, on the wire or decoded, aren't searched, so a search stays quick.</summary>
    public const long MaxBodyLength = 16L * 1024 * 1024;

    /// <summary>Whether either body contains the text, ignoring case. Binary and unreadable bodies never match.</summary>
    public static async Task<bool> ContainsAsync(CapturedExchange capture, string text, CancellationToken cancellationToken)
    {
        return await BodyContainsAsync(capture.RequestBody, capture.RequestHeaders, text, cancellationToken) ||
            await BodyContainsAsync(capture.ResponseBody, capture.ResponseHeaders, text, cancellationToken);
    }

    /// <summary>Whether a body is too large to search.</summary>
    public static bool IsTooLarge(CapturedBody? body)
    {
        return body?.Length > MaxBodyLength;
    }

    private static async Task<bool> BodyContainsAsync(
        CapturedBody? body, IReadOnlyList<CapturedHeader> headers, string text, CancellationToken cancellationToken)
    {
        if (body is not { Length: > 0 } || IsTooLarge(body))
        {
            return false;
        }

        byte[] bytes;
        try
        {
            await using var file = body.OpenRead();
            if (file is null)
            {
                return false;
            }

            bytes = new byte[Math.Min(body.Length, file.Length)];
            var read = await file.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
            bytes = read == bytes.Length ? bytes : bytes[..read];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The list was cleared, or the file is gone for another reason.
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return BodyFormatter.Decode(body, bytes, headers, MaxBodyLength).Text?
            .Contains(text, StringComparison.OrdinalIgnoreCase) == true;
    }
}
