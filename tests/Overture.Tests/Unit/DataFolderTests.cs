using Overture.Contracts;
using Overture.Contracts.Agents;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class DataFolderTests
{
    [Test]
    public async Task FromArguments_DataOption_ReturnsThatFolder()
    {
        // Arrange
        var root = Path.Combine(TestEnvironment.Root, "given");
        string[] arguments = ["--port", "9100", DataFolder.Option, root];

        // Act
        var data = DataFolder.FromArguments(arguments);

        // Assert
        await Assert.That(data.Root).IsEqualTo(root);
        await Assert.That(data.CertificateAuthority).IsEqualTo(Path.Combine(root, "ca"));
        await Assert.That(data.Settings).IsEqualTo(Path.Combine(root, "settings.json"));
    }

    [Test]
    public async Task FromArguments_NoDataOption_ReturnsTheFolderFromTheEnvironment()
    {
        // Arrange
        string[] arguments = ["--port", "9100"];

        // Act
        var data = DataFolder.FromArguments(arguments);

        // Assert
        await Assert.That(data.Root).IsEqualTo(DataFolder.FromEnvironment().Root);
    }

    [Test]
    public async Task NameFor_SameFolderWrittenDifferently_ReturnsTheSameName()
    {
        // Arrange
        var root = Path.Combine(TestEnvironment.Root, "pipe");

        // Act
        var plain = AgentPipe.NameFor(new DataFolder(root));
        var trailing = AgentPipe.NameFor(new DataFolder(root + Path.DirectorySeparatorChar));
        var other = AgentPipe.NameFor(new DataFolder(root + "-other"));

        // Assert
        await Assert.That(trailing).IsEqualTo(plain);
        await Assert.That(other).IsNotEqualTo(plain);
    }
}
