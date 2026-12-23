using System.Reflection;
using System.Text.RegularExpressions;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

/// <summary>Keeps every test filterable by category, and unit test names in Method_Scenario_ExpectedResult form.</summary>
[UnitTest]
public sealed class TestConventionTests
{
    private static readonly Regex UnitTestName = new(
        "^[A-Z][A-Za-z0-9]*_[A-Z][A-Za-z0-9]*_[A-Z][A-Za-z0-9]*$", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static IEnumerable<Type> TestClasses => typeof(TestConventionTests).Assembly.GetTypes()
        .Where(type => type.GetMethods().Any(method => method.IsDefined(typeof(TestAttribute))));

    [Test]
    public async Task TestClasses_InEachFolder_CarryTheMatchingCategoryAndAreSealed()
    {
        // Arrange
        var classes = TestClasses.ToArray();

        // Act
        var misplaced = classes
            .Where(type => !type.IsSealed || !HasMatchingCategory(type))
            .Select(type => type.FullName)
            .ToArray();

        // Assert
        await Assert.That(classes.Length).IsGreaterThan(0);
        await Assert.That(misplaced).IsEmpty();
    }

    [Test]
    public async Task UnitTestMethods_AllOfThem_FollowMethodScenarioExpectedResultNaming()
    {
        // Arrange
        var methods = TestClasses
            .Where(type => type.IsDefined(typeof(UnitTestAttribute)))
            .SelectMany(type => type.GetMethods().Where(method => method.IsDefined(typeof(TestAttribute))));

        // Act
        var misnamed = methods
            .Where(method => !UnitTestName.IsMatch(method.Name))
            .Select(method => $"{method.DeclaringType!.Name}.{method.Name}")
            .ToArray();

        // Assert
        await Assert.That(misnamed).IsEmpty();
    }

    private static bool HasMatchingCategory(Type type)
    {
        var unit = type.IsDefined(typeof(UnitTestAttribute));
        var integration = type.IsDefined(typeof(IntegrationTestAttribute));
        return (IsIn(type, "Overture.Tests.Unit") && unit && !integration) ||
            (IsIn(type, "Overture.Tests.Integration") && integration && !unit);
    }

    private static bool IsIn(Type type, string root)
    {
        return type.Namespace == root || type.Namespace?.StartsWith(root + ".", StringComparison.Ordinal) == true;
    }
}
