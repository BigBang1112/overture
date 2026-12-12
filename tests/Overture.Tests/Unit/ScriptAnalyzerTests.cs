using Overture.Contracts.Rules;
using Overture.Desktop.Rules;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class ScriptAnalyzerTests
{
    [Test]
    public async Task Complete_AfterParameterDot_OffersInstanceMembers(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = "void OnRequest(Request request)\n{\n    request.\n}\n";

        // Act
        var completions = ScriptAnalyzer.Complete(source, source.IndexOf('.', StringComparison.Ordinal) + 1, cancellationToken);

        // Assert
        var names = completions.Items.Select(item => item.Text).ToArray();
        await Assert.That(names).Contains("Headers").And.Contains("BodyText").And.Contains("Url").And.Contains("Method");
        await Assert.That(names).DoesNotContain("ReferenceEquals");
        await Assert.That(completions.Length).IsEqualTo(0);
        var headers = completions.Items.Single(item => item.Text == "Headers");
        await Assert.That(headers.Kind).IsEqualTo("Property");
        await Assert.That(headers.Description).Contains("Headers");
    }

    [Test]
    public async Task Complete_PartialMemberAfterChainedDot_ReportsReplacedSpan(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = "void OnResponse(Response response) { response.Headers.Rem }";
        var position = source.IndexOf("Rem", StringComparison.Ordinal) + 3;

        // Act
        var completions = ScriptAnalyzer.Complete(source, position, cancellationToken);

        // Assert
        await Assert.That(completions.Start).IsEqualTo(position - 3);
        await Assert.That(completions.Length).IsEqualTo(3);
        await Assert.That(completions.Items.Select(item => item.Text)).Contains("Remove").And.Contains("Set");
    }

    [Test]
    public async Task Complete_AfterTypeName_OffersStaticMembersOnly(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = "var joined = string.";

        // Act
        var completions = ScriptAnalyzer.Complete(source, source.Length, cancellationToken);

        // Assert
        var names = completions.Items.Select(item => item.Text).ToArray();
        await Assert.That(names).Contains("Join");
        await Assert.That(names).DoesNotContain("Length");
        await Assert.That(completions.Items.Single(item => item.Text == "Join").Description).Contains("overloads");
    }

    [Test]
    public async Task Complete_TopLevelPrefix_OffersApiTypesLocalsAndKeywords(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = "var count = 1;\nvoid OnRequest(Re";

        // Act
        var completions = ScriptAnalyzer.Complete(source, source.Length, cancellationToken);

        // Assert
        var names = completions.Items.Select(item => item.Text).ToArray();
        await Assert.That(names).Contains("Request").And.Contains("Response").And.Contains("count").And.Contains("return");
        await Assert.That(completions.Start).IsEqualTo(source.Length - 2);
    }

    [Test]
    [Arguments("var text = \"request.")]
    [Arguments("// request.")]
    public async Task Complete_InsideStringOrComment_OffersNothing(string source, CancellationToken cancellationToken)
    {
        // Act
        var completions = ScriptAnalyzer.Complete(source, source.Length, cancellationToken);

        // Assert
        await Assert.That(completions.Items).IsEmpty();
    }

    [Test]
    public async Task Diagnose_UnknownMember_ReportsSpanOfTheName(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = "void OnRequest(Request request)\n{\n    request.Missing();\n}\n";

        // Act
        var problems = ScriptAnalyzer.Diagnose(source, cancellationToken);

        // Assert
        var problem = problems.Single();
        await Assert.That(problem.Severity).IsEqualTo(ScriptDiagnosticSeverity.Error);
        await Assert.That(problem.Id).IsEqualTo("CS1061");
        await Assert.That(source.Substring(problem.Start, problem.Length)).IsEqualTo("Missing");
        await Assert.That(problem.Location).IsEqualTo("Line 3, column 13");
    }
}
