namespace Overture.Desktop.Rules;

/// <summary>One overload of the method a script is calling.</summary>
/// <param name="Head">What comes before the parameters, such as <c>void Request.Respond</c>.</param>
/// <param name="ActiveParameter">The parameter the caret's argument is for, or -1 when it has none for it.</param>
internal sealed record ScriptSignature(string Head, IReadOnlyList<string> Parameters, int ActiveParameter);
