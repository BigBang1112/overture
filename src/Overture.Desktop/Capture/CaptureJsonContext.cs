using System.Text.Json;
using System.Text.Json.Serialization;
using Overture.Contracts.Captures;

namespace Overture.Desktop.Capture;

/// <summary>The serializer for saved captures, generated at build time so trimming keeps what it needs.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(CapturedExchange))]
internal sealed partial class CaptureJsonContext : JsonSerializerContext;
