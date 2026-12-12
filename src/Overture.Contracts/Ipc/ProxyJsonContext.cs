using System.Text.Json;
using System.Text.Json.Serialization;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Ipc.Worker;

namespace Overture.Contracts.Ipc;

/// <summary>
/// Serializers for every channel between Overture processes, generated at build time so no process spends startup
/// reflecting over the messages and the proxy can be compiled ahead of time.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ProxyEvent))]
[JsonSerializable(typeof(ProxyCommand))]
[JsonSerializable(typeof(WorkerCommand))]
[JsonSerializable(typeof(WorkerReply))]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentReply))]
internal sealed partial class ProxyJsonContext : JsonSerializerContext;
