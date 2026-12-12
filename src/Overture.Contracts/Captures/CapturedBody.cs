using System.Text.Json.Serialization;

namespace Overture.Contracts.Captures;

/// <param name="Preview">The first bytes of the body as sent on the wire, still content-encoded.</param>
/// <param name="Length">The number of body bytes transferred so far.</param>
/// <param name="IsComplete">Whether the body finished transferring, which makes <paramref name="Length"/> final.</param>
public sealed record CapturedBody(byte[] Preview, long Length, bool IsComplete)
{
    [JsonIgnore]
    public bool IsTruncated => Length > Preview.Length;
}
