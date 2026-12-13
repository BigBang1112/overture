namespace Overture.Desktop.Inspector;

/// <summary>How the Body tab shows one side's body.</summary>
internal enum BodyViewKind
{
    /// <summary>Only a message, such as that there is no body.</summary>
    Message,
    Json,
    Xml,
    Image,
    Text,
    Hex
}
