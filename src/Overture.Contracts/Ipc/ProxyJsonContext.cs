using System.Text.Json;
using System.Text.Json.Serialization;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;

namespace Overture.Contracts.Ipc;

/// <summary>
/// Serializers for the channel between the desktop and the proxy, generated at build time so neither spends startup
/// reflecting over the messages and the proxy can be compiled ahead of time.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ProxyEvent))]
[JsonSerializable(typeof(ProxyCommand))]
internal sealed partial class ProxyJsonContext : JsonSerializerContext;
