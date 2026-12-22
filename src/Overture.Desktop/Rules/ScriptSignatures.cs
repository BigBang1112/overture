namespace Overture.Desktop.Rules;

/// <summary>The overloads of the call around the caret.</summary>
/// <param name="Start">The offset of the call's opening parenthesis.</param>
/// <param name="Selected">The overload that fits the arguments written so far.</param>
internal sealed record ScriptSignatures(int Start, IReadOnlyList<ScriptSignature> Items, int Selected);
