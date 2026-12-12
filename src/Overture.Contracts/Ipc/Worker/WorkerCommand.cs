using System.Text.Json.Serialization;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>A message from the proxy to the rules worker.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(LoadScript), "load")]
[JsonDerivedType(typeof(RunRequestRule), "request")]
public abstract record WorkerCommand;
