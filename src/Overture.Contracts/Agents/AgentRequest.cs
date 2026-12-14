using System.Text.Json.Serialization;

namespace Overture.Contracts.Agents;

/// <summary>
/// A message from the MCP helper to the desktop. Each connection carries a <see cref="AgentHello"/> and then one
/// request, so the helper keeps no session and permissions are checked on every call.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AgentHello), "hello")]
[JsonDerivedType(typeof(GetStatusRequest), "get-status")]
[JsonDerivedType(typeof(ListCapturesRequest), "list-captures")]
[JsonDerivedType(typeof(GetCaptureRequest), "get-capture")]
[JsonDerivedType(typeof(SetRecordingRequest), "set-recording")]
[JsonDerivedType(typeof(ShowCaptureRequest), "show-capture")]
[JsonDerivedType(typeof(WaitForCaptureRequest), "wait-for-capture")]
[JsonDerivedType(typeof(ActivateRequest), "activate")]
[JsonDerivedType(typeof(GetRulesRequest), "get-rules")]
[JsonDerivedType(typeof(ProposeRulesRequest), "propose-rules")]
[JsonDerivedType(typeof(SetSlowNetworkRequest), "set-slow-network")]
public abstract record AgentRequest;
