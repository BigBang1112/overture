using System.Text.Json.Serialization;

namespace Overture.Contracts.Captures;

[JsonConverter(typeof(JsonStringEnumConverter<CaptureKind>))]
public enum CaptureKind
{
    Http,
    Tunnel
}
