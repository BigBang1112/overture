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
    [Arguments("var x = request.Headers[\"|\"];", true)]
    [Arguments("var x = request.Headers[\"|", true)]
    [Arguments("request.Headers.Contains(\"Content-T|\");", true)]
    [Arguments("request.Headers.Set(\"|\", \"\");", false)]
    [Arguments("request.Respond(200, new Dictionary<string, string> { [\"|\"] = \"\" });", false)]
    public async Task Complete_HeaderNameString_OffersHeaderNames(string body, bool offersManaged, CancellationToken cancellationToken)
    {
        // Arrange
        var (source, position) = InRequestHook(body);

        // Act
        var completions = ScriptAnalyzer.Complete(source, position, cancellationToken);

        // Assert
        var names = completions.Items.Select(item => item.Text).ToArray();
        await Assert.That(names).Contains("Content-Type").And.Contains("Authorization");
        await Assert.That(names.Contains("Host")).IsEqualTo(offersManaged);
        await Assert.That(completions.InString).IsTrue();
        await Assert.That(source[completions.Start - 1]).IsEqualTo('"');
        await Assert.That(completions.Start + completions.Length).IsEqualTo(position);
    }

    [Test]
    [Arguments("if (request.Method == \"|\") { }")]
    [Arguments("if (request.Method is \"GET\" or \"P|\") { }")]
    public async Task Complete_StringComparedWithMethod_OffersHttpMethods(string body, CancellationToken cancellationToken)
    {
        // Arrange
        var (source, position) = InRequestHook(body);

        // Act
        var completions = ScriptAnalyzer.Complete(source, position, cancellationToken);

        // Assert
        await Assert.That(completions.Items.Select(item => item.Text)).Contains("POST");
    }

    [Test]
    [Arguments("request.Headers.Set(\"X-Test\", \"|\");")]
    [Arguments("var x = request.Headers[\"Accept\"|];")]
    [Arguments("var x = $\"re|\";")]
    [Arguments("/* re| */")]
    [Arguments("var x = new Dictionary<string, string>(); x[\"|\"] = \"\";")]
    public async Task Complete_OtherLiteral_OffersNothing(string body, CancellationToken cancellationToken)
    {
        // Arrange
        var (source, position) = InRequestHook(body);

        // Act
        var completions = ScriptAnalyzer.Complete(source, position, cancellationToken);

        // Assert
        await Assert.That(completions.Items).IsEmpty();
    }

    [Test]
    public async Task Complete_LaterArgument_OffersNamesOfTheRemainingParameters(CancellationToken cancellationToken)
    {
        // Arrange
        var (source, position) = InRequestHook("request.Respond(200, b|);");

        // Act
        var completions = ScriptAnalyzer.Complete(source, position, cancellationToken);

        // Assert
        var names = completions.Items.Where(item => item.Kind == "Argument").Select(item => item.Text).ToArray();
        await Assert.That(names).IsEquivalentTo(["body:", "headers:"]);
        await Assert.That(completions.Items.Single(item => item.Text == "body:").Insertion).IsEqualTo("body: ");
    }

    [Test]
    [Arguments("", "void OnRequest(Request request)\n{\n    \n}")]
    [Arguments("void OnResponse(Response response) { }\nOnR", "void OnRequest(Request request)\n{\n    \n}")]
    [Arguments("void OnR", "OnRequest(Request request)\n{\n    \n}")]
    public async Task Complete_WhereAMethodCanStart_OffersWholeHook(string source, string insertion, CancellationToken cancellationToken)
    {
        // Act
        var completions = ScriptAnalyzer.Complete(source, source.Length, cancellationToken);

        // Assert
        await Assert.That(completions.Items.Single(item => item.Text == "OnRequest").Insertion).IsEqualTo(insertion);
    }

    [Test]
    [Arguments("request.", "Body", "byte[]?", "byte[]? Message.Body { get; set; }")]
    [Arguments("request.", "Url", "Uri", "Uri Request.Url { get; }")]
    [Arguments("request.Headers.", "Set", "void", "void Headers.Set(string name, string value)")]
    [Arguments("request.Url.", "Host", "string", "string Uri.Host { get; }")]
    public async Task Complete_Members_ShowTypeAndDescription(
        string body, string member, string valueType, string description, CancellationToken cancellationToken)
    {
        // Arrange
        var (source, position) = InRequestHook(body + "|");

        // Act
        var completions = ScriptAnalyzer.Complete(source, position, cancellationToken);

        // Assert
        var item = completions.Items.Single(item => item.Text == member);
        await Assert.That(item.ValueType).IsEqualTo(valueType);
        await Assert.That(item.Description).IsEqualTo(description);
    }

    [Test]
    [Arguments("request.Headers.Set(|", "void Headers.Set", "string name")]
    [Arguments("request.Headers.Set(\"X\",\n        |);", "void Headers.Set", "string value")]
    [Arguments("request.Headers.Set(value: |);", "void Headers.Set", "string value")]
    [Arguments("request.Headers.Set(string.Concat(\"a\", \"b\"), |);", "void Headers.Set", "string value")]
    [Arguments("request.Respond(200, null, |);", "void Request.Respond", "string? body = null")]
    [Arguments("var x = new Uri(|);", "new Uri", "string uriString")]
    [Arguments("var x = string.Format(\"{0}{1}{2}{3}\", 1, 2, 3, 4, |);", "string string.Format", "params object?[] args")]
    public async Task Signatures_InsideACall_MarkTheCurrentParameter(
        string body, string head, string parameter, CancellationToken cancellationToken)
    {
        // Arrange
        var (source, position) = InRequestHook(body);

        // Act
        var signatures = ScriptAnalyzer.Signatures(source, position, cancellationToken);

        // Assert
        var selected = signatures!.Items[signatures.Selected];
        await Assert.That(selected.Head).IsEqualTo(head);
        await Assert.That(signatures.Items.Where(item => item.ActiveParameter >= 0).Select(item => item.Parameters[item.ActiveParameter]))
            .Contains(parameter);
        await Assert.That(selected.ActiveParameter).IsGreaterThanOrEqualTo(0);
        await Assert.That(source[signatures.Start]).IsEqualTo('(');
    }

    [Test]
    [Arguments("request.Headers.Set(\"a\", \"b\")|;")]
    [Arguments("request.Headers|.Set(\"a\", \"b\");")]
    [Arguments("Missing(|);")]
    [Arguments("new List<int>().ForEach(x => { | });")]
    public async Task Signatures_OutsideAKnownCall_AreNull(string body, CancellationToken cancellationToken)
    {
        // Arrange
        var (source, position) = InRequestHook(body);

        // Act
        var signatures = ScriptAnalyzer.Signatures(source, position, cancellationToken);

        // Assert
        await Assert.That(signatures).IsNull();
    }

    [Test]
    public async Task Complete_InsideAHook_OffersNoOtherHook(CancellationToken cancellationToken)
    {
        // Arrange
        var (source, position) = InRequestHook("On|");

        // Act
        var completions = ScriptAnalyzer.Complete(source, position, cancellationToken);

        // Assert
        await Assert.That(completions.Items.Any(item => item.Kind == "Rule")).IsFalse();
    }

    [Test]
    public async Task RunAsync_CanceledMeanwhile_ReturnsNullInsteadOfThrowing()
    {
        // Arrange
        using var canceling = new CancellationTokenSource();

        // Act
        var problems = await ScriptAnalyzer.RunAsync(
            token =>
            {
                canceling.Cancel();
                return ScriptAnalyzer.Diagnose("var x = 1;", token);
            },
            canceling.Token);

        // Assert
        await Assert.That(problems).IsNull();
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

    /// <summary>A script with statements in its request hook, and the position a bar marks in them.</summary>
    private static (string Source, int Position) InRequestHook(string body)
    {
        var source = $"void OnRequest(Request request)\n{{\n    {body}\n}}\n";
        var position = source.IndexOf('|', StringComparison.Ordinal);
        return (source.Remove(position, 1), position);
    }
}
