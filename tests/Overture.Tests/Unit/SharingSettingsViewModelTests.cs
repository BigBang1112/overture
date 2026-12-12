using Overture.Desktop.Sharing;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class SharingSettingsViewModelTests
{
    [Test]
    public async Task ParseNames_LinesAndCommas_ReturnsDistinctNamesWithoutBlanks()
    {
        // Arrange
        const string Text = "customer_id\r\n  X-Tenant , \n\nCUSTOMER_ID\n---\n";

        // Act
        var names = SharingSettingsViewModel.ParseNames(Text);

        // Assert
        await Assert.That(names).IsEquivalentTo(["customer_id", "X-Tenant"]);
    }
}
