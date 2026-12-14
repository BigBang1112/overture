using Overture.Desktop.About;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class AboutViewModelTests
{
    [Test]
    [Arguments("0.1.0+1a2b3c4d5e6f7a8b", "0.1.0 (1a2b3c4)")]
    [Arguments("0.2.0-beta.1+abc", "0.2.0-beta.1 (abc)")]
    [Arguments("0.1.0", "0.1.0")]
    [Arguments("0.1.0+", "0.1.0")]
    [Arguments(null, "unknown")]
    [Arguments(" ", "unknown")]
    public async Task FormatVersion_BuildVersion_KeepsTheVersionAndShortensTheCommit(string? informational, string expected)
    {
        // Act
        var version = AboutViewModel.FormatVersion(informational);

        // Assert
        await Assert.That(version).IsEqualTo(expected);
    }

    [Test]
    public async Task Details_KnownVersionAndSystem_FitOnOneLine()
    {
        // Arrange
        var about = new AboutViewModel("0.1.0+1a2b3c4d5e", "11.0.0", "Microsoft Windows 10.0.26300 X64");

        // Act
        var details = about.Details;

        // Assert
        await Assert.That(details).IsEqualTo("Overture 0.1.0 (1a2b3c4) · .NET 11.0.0 · Microsoft Windows 10.0.26300 X64");
    }

    [Test]
    public async Task Links_EveryLink_IsAbsoluteHttps()
    {
        // Arrange
        var about = new AboutViewModel();

        // Act
        Uri[] links =
        [
            about.SourceUri, about.IssuesUri, about.ReleasesUri, about.LicenseUri,
            about.KoFiUri, about.PayPalUri, .. about.ThirdParty.Select(component => component.Project)
        ];

        // Assert
        await Assert.That(links.All(link => link is { IsAbsoluteUri: true, Scheme: "https" })).IsTrue();
        await Assert.That(about.IssuesUri.AbsoluteUri).IsEqualTo("https://github.com/BigBang1112/overture/issues");
        await Assert.That(about.LicenseUri.AbsoluteUri).IsEqualTo("https://github.com/BigBang1112/overture/blob/main/LICENSE");
    }

    [Test]
    public async Task ThirdParty_EveryComponent_IsListedOnceWithALicense()
    {
        // Arrange
        var about = new AboutViewModel();

        // Act
        var names = about.ThirdParty.Select(component => component.Name).ToList();

        // Assert
        await Assert.That(names.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(names.Count);
        await Assert.That(about.ThirdParty.All(component => component.License.Length > 0)).IsTrue();
    }
}
