using System.Text;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Commands;
using Overture.Desktop.Inspector;

namespace Overture.Desktop.Resend;

/// <summary>A captured request as the Edit and resend dialog starts from it.</summary>
/// <param name="HeadersText">The headers as "Name: Value" lines, without those Overture sets itself.</param>
/// <param name="BodyText">The body to edit, or null when it can't be edited here.</param>
/// <param name="KeptBody">The captured body, sent unchanged because it can't be edited here.</param>
/// <param name="BodyNote">What happens to a body that can't be edited, or why the request can't be sent.</param>
internal sealed record ResendDraft(
    string Method, string Url, string HeadersText, string? BodyText, CapturedBody? KeptBody, string? BodyNote)
{
    /// <summary>The largest body the dialog lets the user edit.</summary>
    public const int EditableBodyLimit = 1024 * 1024;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    /// <summary>Whether the dialog has a body to send: an edited one or the captured one.</summary>
    public bool CanSend => BodyText is not null || KeptBody is not null;

    public static async Task<ResendDraft> LoadAsync(CapturedExchange capture, CancellationToken cancellationToken)
    {
        var headers = string.Join('\n', capture.RequestHeaders
            .Where(header => !ResendRequest.IsManaged(header.Name))
            .Select(header => $"{header.Name}: {header.Value}"));
        var (text, kept, note) = await LoadBodyAsync(capture, cancellationToken);
        return new ResendDraft(capture.Method, capture.Url, headers, text, kept, note);
    }

    private static async Task<(string? Text, CapturedBody? Kept, string? Note)> LoadBodyAsync(
        CapturedExchange capture, CancellationToken cancellationToken)
    {
        var body = capture.RequestBody;
        if (body is null || (body.Length == 0 && body.IsComplete && !body.StorageFailed))
        {
            return (string.Empty, null, null);
        }

        if (!body.IsComplete || body.StorageFailed || body.File is null)
        {
            return (null, null, "The body wasn't captured in full, so this request can't be resent.");
        }

        var size = BodyFormatter.FormatSize(body.Length);
        var encoding = BodyFormatter.FindHeader(capture.RequestHeaders, "Content-Encoding")?.Trim();
        if (encoding is { Length: > 0 } && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
        {
            return (null, body, $"The body ({size}, {encoding}) is sent as captured. Encoded bodies can't be edited here.");
        }

        if (body.Length > EditableBodyLimit)
        {
            return (null, body,
                $"The body ({size}) is sent as captured. Only bodies up to {BodyFormatter.FormatSize(EditableBodyLimit)} can be edited here.");
        }

        byte[] bytes;
        try
        {
            bytes = await ReadAsync(body, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, null, "Overture could not read the captured body, so this request can't be resent.");
        }

        if (bytes.Length != body.Length)
        {
            return (null, null, "The captured body is no longer complete, so this request can't be resent.");
        }

        try
        {
            return (StrictUtf8.GetString(bytes), null, null);
        }
        catch (DecoderFallbackException)
        {
            return (null, body, $"The body ({size}) is sent as captured. It isn't UTF-8 text, so it can't be edited here.");
        }
    }

    private static async Task<byte[]> ReadAsync(CapturedBody body, CancellationToken cancellationToken)
    {
        await using var file = body.OpenRead();
        if (file is null)
        {
            return [];
        }

        var bytes = new byte[Math.Min(body.Length, Math.Max(0, file.Length))];
        var read = await file.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
        return read == bytes.Length ? bytes : bytes[..read];
    }
}
