using System.Text.Json.Serialization;

namespace Overture.Contracts.Agents;

/// <summary>The desktop's answer to an <see cref="AgentRequest"/>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AgentWelcome), "welcome")]
[JsonDerivedType(typeof(AgentError), "error")]
[JsonDerivedType(typeof(AgentStatus), "status")]
[JsonDerivedType(typeof(CaptureList), "capture-list")]
[JsonDerivedType(typeof(CaptureDetails), "capture-details")]
[JsonDerivedType(typeof(AgentDone), "done")]
public abstract record AgentReply;
