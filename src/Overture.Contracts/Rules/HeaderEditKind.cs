using System.Text.Json.Serialization;

namespace Overture.Contracts.Rules;

[JsonConverter(typeof(JsonStringEnumConverter<HeaderEditKind>))]
public enum HeaderEditKind
{
    /// <summary>Replaces every field with the name by one field with the value.</summary>
    Set,

    /// <summary>Adds a field after the existing ones.</summary>
    Add,

    /// <summary>Removes every field with the name.</summary>
    Remove
}
