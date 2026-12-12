using System.Text.Json.Serialization;

namespace Overture.Contracts.Captures;

[JsonConverter(typeof(JsonStringEnumConverter<CaptureState>))]
public enum CaptureState
{
    InProgress,
    Completed,
    Failed
}
