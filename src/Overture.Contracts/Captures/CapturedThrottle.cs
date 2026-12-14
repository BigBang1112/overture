using Overture.Contracts.Throttling;

namespace Overture.Contracts.Captures;

/// <summary>The simulated slow network an exchange went through.</summary>
/// <param name="Host">The host or pattern whose limits applied, or <see langword="null"/> for the limits for all hosts.</param>
public sealed record CapturedThrottle(string? Host, NetworkLimits Limits);
