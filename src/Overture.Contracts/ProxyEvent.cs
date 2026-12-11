using System.Text.Json.Serialization;

namespace Overture.Contracts;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ProxyListening), "listening")]
[JsonDerivedType(typeof(CapturedExchange), "capture")]
[JsonDerivedType(typeof(CapturesDropped), "dropped")]
public abstract record ProxyEvent;
