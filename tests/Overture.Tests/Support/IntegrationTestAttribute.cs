namespace Overture.Tests.Support;

/// <summary>
/// A test of components working together, such as the real proxy process, loopback servers, the headless desktop,
/// or the system trust store. Run these alone with <c>--treenode-filter "/*/*/*/*[Category=Integration]"</c>.
/// </summary>
public sealed class IntegrationTestAttribute() : CategoryAttribute(Name)
{
    public const string Name = "Integration";
}
