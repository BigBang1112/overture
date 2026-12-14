using Overture.Contracts.Captures;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>A response an <c>OnRequest</c> rule gave in place of forwarding the request to the server.</summary>
/// <param name="Headers">The header fields the rule set; Overture adds <c>Content-Length</c> itself.</param>
public sealed record RuleAnswer(int StatusCode, IReadOnlyList<CapturedHeader> Headers);
