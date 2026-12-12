using System.Text.Json;
using System.Text.Json.Serialization;

namespace Overture.Desktop.Settings;

/// <summary>The settings file's serializer, generated at build time so loading settings needs no reflection.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DesktopSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
