using System.Text.Json.Serialization;

namespace Overture.Contracts;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ProxyListening), "listening")]
[JsonDerivedType(typeof(CapturedExchange), "capture")]
[JsonDerivedType(typeof(CapturesDropped), "dropped")]
public abstract record ProxyEvent;

public sealed record ProxyListening(int Port) : ProxyEvent;

public sealed record CapturedExchange(string Method, string Url, int StatusCode) : ProxyEvent;

public sealed record CapturesDropped(long Count) : ProxyEvent;
