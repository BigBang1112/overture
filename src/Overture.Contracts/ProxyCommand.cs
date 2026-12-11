using System.Text.Json.Serialization;

namespace Overture.Contracts;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SetRecording), "set-recording")]
public abstract record ProxyCommand;
