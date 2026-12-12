namespace Overture.Contracts.Rules;

public enum HeaderEditKind
{
    /// <summary>Replaces every field with the name by one field with the value.</summary>
    Set,

    /// <summary>Adds a field after the existing ones.</summary>
    Add,

    /// <summary>Removes every field with the name.</summary>
    Remove
}
