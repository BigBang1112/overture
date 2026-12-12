namespace Overture.Proxy.Rules;

/// <summary>The last script that loaded successfully, which the worker is running.</summary>
internal sealed record ActiveScript(int Version, string Source, bool HasRequestRule, bool HasResponseRule);
