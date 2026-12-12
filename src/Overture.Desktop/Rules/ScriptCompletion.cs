namespace Overture.Desktop.Rules;

/// <summary>One completion candidate; overloads share one entry.</summary>
/// <param name="Kind">What the symbol is, such as Method or Property, for the list's detail text.</param>
/// <param name="Description">The symbol's signature, with the number of other overloads.</param>
internal sealed record ScriptCompletion(string Text, string Kind, string Description);
