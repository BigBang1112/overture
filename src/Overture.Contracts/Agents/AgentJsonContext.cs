using System.Text.Json;
using System.Text.Json.Serialization;

namespace Overture.Contracts.Agents;

/// <summary>
/// Serializers for the agent pipe between the helper and the desktop, generated at build time so the helper can be
/// compiled ahead of time.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentReply))]
internal sealed partial class AgentJsonContext : JsonSerializerContext;
