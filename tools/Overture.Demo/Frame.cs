namespace Overture.Demo;

/// <summary>A recorded frame and how long the GIF shows it.</summary>
/// <param name="Milliseconds">A multiple of 10, since GIF delays count hundredths of a second.</param>
internal sealed record Frame(string Path, int Milliseconds);
