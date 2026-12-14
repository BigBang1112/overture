using System.Text.Json;
using System.Text.Json.Serialization;

namespace Overture.Cli;

/// <summary>Serializers for the tools' arguments, generated at build time so the helper runs as native code.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(long?))]
[JsonSerializable(typeof(SlowNetworkHost[]))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
