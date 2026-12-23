namespace Overture.Tests.Support;

/// <summary>
/// A fast test of one behavior in the test process, even if several types take part. It may use temp files, but never
/// starts processes, opens network connections, or reads system stores. Run these alone with <c>--treenode-filter "/*/*/*/*[Category=Unit]"</c>.
/// </summary>
public sealed class UnitTestAttribute() : CategoryAttribute(Name)
{
    public const string Name = "Unit";
}
