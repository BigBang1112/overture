using System.Text.Json.Serialization;
using Overture.Contracts.Captures;

namespace Overture.Contracts.Ipc.Events;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ProxyListening), "listening")]
[JsonDerivedType(typeof(ListenFailed), "listen-failed")]
[JsonDerivedType(typeof(RecordingChanged), "recording")]
[JsonDerivedType(typeof(InspectionChanged), "inspection")]
[JsonDerivedType(typeof(CapturedExchange), "capture")]
[JsonDerivedType(typeof(CapturesDropped), "dropped")]
[JsonDerivedType(typeof(RulesChanged), "rules")]
public abstract record ProxyEvent;
