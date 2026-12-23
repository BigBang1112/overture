using Overture.Desktop.Sharing;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class SecretNamesTests
{
    [Test]
    [Arguments("Authorization", "Header", true)]
    [Arguments("Proxy-Authorization", "Header", true)]
    [Arguments("X-Api-Key", "Header", true)]
    [Arguments("X-Auth-Token", "Header", true)]
    [Arguments("X-Session-Id", "Header", true)]
    [Arguments("X-CSRF-Token", "Header", true)]
    [Arguments("Content-Type", "Header", false)]
    [Arguments("WWW-Authenticate", "Header", false)]
    [Arguments("Access-Control-Allow-Credentials", "Header", false)]
    [Arguments("access_token", "Query", true)]
    [Arguments("client_secret", "Query", true)]
    [Arguments("code", "Query", true)]
    [Arguments("key", "Query", true)]
    [Arguments("state", "Query", false)]
    [Arguments("page", "Query", false)]
    [Arguments("newPassword", "Json", true)]
    [Arguments("apiKey", "Json", true)]
    [Arguments("refreshToken", "Json", true)]
    [Arguments("code", "Json", false)]
    [Arguments("key", "Json", false)]
    [Arguments("authority", "Json", false)]
    [Arguments("name", "Json", false)]
    [Arguments("p", "Xml", true)]
    [Arguments("Password", "Xml", true)]
    [Arguments("key", "Xml", false)]
    [Arguments("p", "Query", false)]
    [Arguments("p", "Json", false)]
    public async Task IsSecret_BuiltInNames_MatchesSecretLikeNamesOnly(string name, string context, bool expected)
    {
        // Arrange
        var names = SecretNames.BuiltIn;

        // Act
        var isSecret = names.IsSecret(name, Enum.Parse<NameContext>(context));

        // Assert
        await Assert.That(isSecret).IsEqualTo(expected);
    }

    [Test]
    public async Task IsSecret_ExtraName_MatchesWithoutCaseOrSeparators()
    {
        // Arrange
        var names = new SecretNames(["customer_id"]);

        // Act
        var header = names.IsSecret("X-Customer-Id", NameContext.Header);
        var json = names.IsSecret("customerId", NameContext.Json);

        // Assert
        await Assert.That(header).IsFalse();
        await Assert.That(json).IsTrue();
    }
}
