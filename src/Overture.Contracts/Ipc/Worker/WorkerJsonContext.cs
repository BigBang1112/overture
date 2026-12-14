using System.Text.Json;
using System.Text.Json.Serialization;

namespace Overture.Contracts.Ipc.Worker;

/// <summary>Serializers for the channel between the proxy and the rules worker, generated at build time.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(WorkerCommand))]
[JsonSerializable(typeof(WorkerReply))]
internal sealed partial class WorkerJsonContext : JsonSerializerContext;
