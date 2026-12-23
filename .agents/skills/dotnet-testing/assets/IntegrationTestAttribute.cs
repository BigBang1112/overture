namespace App.Tests.Support;

/// <summary>
/// A test of components working together, such as a real process or a loopback server. Run these alone with
/// <c>--treenode-filter "/*/*/*/*[Category=Integration]"</c>.
/// </summary>
public sealed class IntegrationTestAttribute() : CategoryAttribute(Name)
{
    public const string Name = "Integration";
}
