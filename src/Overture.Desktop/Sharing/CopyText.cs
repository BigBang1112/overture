namespace Overture.Desktop.Sharing;

/// <summary>Text to put on the clipboard, and what to tell the user about it.</summary>
/// <param name="Text">The text to copy, or null when there is nothing to copy.</param>
/// <param name="Notice">What was copied, or why nothing was.</param>
internal sealed record CopyText(string? Text, string Notice);
