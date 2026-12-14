namespace Overture.Desktop.Throttling;

/// <summary>A ready-made set of limits for all hosts.</summary>
/// <param name="Description">What the preset simulates, for its tooltip.</param>
internal sealed record ThrottlePreset(string Name, string Description, UiCommand Use);
