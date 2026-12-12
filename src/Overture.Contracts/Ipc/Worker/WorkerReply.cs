using System.Text.Json.Serialization;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>A message from the rules worker to the proxy.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ScriptLoaded), "loaded")]
[JsonDerivedType(typeof(RuleCompleted), "completed")]
public abstract record WorkerReply;
