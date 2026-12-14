namespace Overture.Desktop.Agents;

/// <summary>The app's own handlers for what agents may control, the same ones its buttons use.</summary>
/// <param name="SetRecordingAsync">Pauses or resumes recording; false when the proxy isn't running.</param>
/// <param name="ShowCapture">Selects a request in the Capture workspace.</param>
/// <param name="ProposalReceived">Tells the user that an agent proposed a rules change.</param>
internal sealed record AgentActions(
    Func<bool, CancellationToken, Task<bool>> SetRecordingAsync, Action<long> ShowCapture, Action? ProposalReceived = null);
