namespace Overture.Contracts.Rules;

/// <summary>One change a rule made to a message's header fields, in the order the rule made it.</summary>
/// <param name="Value">The new value; <see langword="null"/> for <see cref="HeaderEditKind.Remove"/>.</param>
public sealed record HeaderEdit(HeaderEditKind Kind, string Name, string? Value);
