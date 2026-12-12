namespace Overture.Contracts.Agents;

/// <param name="Text">The redacted text, or null when the body has none to share, such as a binary body.</param>
/// <param name="Length">The body's size on the wire, in bytes.</param>
/// <param name="IsTruncated">Whether the text stops before the end of the body.</param>
/// <param name="Note">Why there is no text, or what to know about it.</param>
public sealed record AgentBody(string? Text, string? MediaType, long Length, bool IsTruncated, string? Note);
