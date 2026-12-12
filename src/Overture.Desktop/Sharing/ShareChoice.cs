using Overture.Contracts.Agents;

namespace Overture.Desktop.Sharing;

/// <summary>What the user chose in the share dialog.</summary>
/// <param name="Detail">How much of the requests agents see.</param>
/// <param name="AllowSharedAccess">Whether to let agents see shared requests, when Settings let them see nothing.</param>
internal sealed record ShareChoice(AgentDetail Detail, bool AllowSharedAccess);
