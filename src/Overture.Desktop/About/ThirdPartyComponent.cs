namespace Overture.Desktop.About;

/// <summary>Software Overture ships with, under its own license.</summary>
/// <param name="License">An SPDX license identifier.</param>
internal sealed record ThirdPartyComponent(string Name, string License, Uri Project);
