namespace Overture.Tests;

internal static class DesktopTests
{
    /// <summary>
    /// Desktop tests share the session's data folder, where the desktop keeps its settings, so they run one at a
    /// time.
    /// </summary>
    public const string Key = "desktop";
}
