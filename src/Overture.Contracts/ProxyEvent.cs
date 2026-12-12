using System.Text.Json.Serialization;

namespace Overture.Contracts;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ProxyListening), "listening")]
[JsonDerivedType(typeof(ListenFailed), "listen-failed")]
[JsonDerivedType(typeof(RecordingChanged), "recording")]
[JsonDerivedType(typeof(InspectionChanged), "inspection")]
[JsonDerivedType(typeof(CapturedExchange), "capture")]
[JsonDerivedType(typeof(CapturesDropped), "dropped")]
public abstract record ProxyEvent;
