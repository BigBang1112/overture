using Overture.Contracts.Captures;
using Overture.Contracts.Rules;
using Overture.Desktop.Inspector;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class RuleTraceTests
{
    [Test]
    public async Task Create_RuleAnsweredTheRequest_SaysSoInsteadOfCountingChanges()
    {
        // Arrange
        var run = new CapturedRuleRun(2, RuleOutcome.Applied, [], null) { AnsweredWith = 503, BodyOffered = true };

        // Act
        var trace = RuleTrace.Create(run, "request", "OnRequest", null);
        var brief = RuleTrace.Brief(run, "OnRequest");

        // Assert
        await Assert.That(trace.Summary).IsEqualTo("OnRequest · version 2 · answered with 503 Service Unavailable");
        await Assert.That(trace.IsProblem).IsFalse();
        await Assert.That(trace.Changes).IsEquivalentTo(
            ["Answered with 503 Service Unavailable instead of sending the request to the server"]);
        await Assert.That(brief).IsEqualTo("OnRequest answered with 503 Service Unavailable");
    }

    [Test]
    public async Task Create_AppliedEditsAndBody_ListsEveryChange()
    {
        // Arrange
        var run = new CapturedRuleRun(3, RuleOutcome.Applied,
        [
            new HeaderEdit(HeaderEditKind.Set, "X-Name", "one"),
            new HeaderEdit(HeaderEditKind.Add, "X-Rule", "two"),
            new HeaderEdit(HeaderEditKind.Remove, "Accept", null)
        ], null)
        {
            ReplacedBodyLength = 2048,
            BodyOffered = true
        };

        // Act
        var trace = RuleTrace.Create(run, "response", "OnResponse", new CapturedBody(10, true));

        // Assert
        await Assert.That(trace.Title).IsEqualTo("Response rule");
        await Assert.That(trace.Summary).IsEqualTo("OnResponse · version 3 · applied 4 changes");
        await Assert.That(trace.IsProblem).IsFalse();
        await Assert.That(trace.ChangesTitle).IsEqualTo("Changes");
        await Assert.That(trace.Changes[0]).IsEqualTo("Set X-Name: one");
        await Assert.That(trace.Changes[1]).IsEqualTo("Added X-Rule: two");
        await Assert.That(trace.Changes[2]).IsEqualTo("Removed Accept");
        await Assert.That(trace.Changes[3]).StartsWith("Replaced the body (");
        await Assert.That(trace.BodyNote).IsNull();
    }

    [Test]
    [Arguments(RuleOutcome.TimedOut, "OnRequest · version 1 · timed out, so the original request was forwarded")]
    [Arguments(RuleOutcome.InvalidEdit, "OnRequest · version 1 · asked for a change Overture can't make, so the original request was forwarded")]
    public async Task Create_ChangesNotApplied_MarksProblemAndKeepsError(RuleOutcome outcome, string summary)
    {
        // Arrange
        var run = new CapturedRuleRun(1, outcome, [new HeaderEdit(HeaderEditKind.Set, "Host", "x")], "Why it failed.");

        // Act
        var trace = RuleTrace.Create(run, "request", "OnRequest", null);

        // Assert
        await Assert.That(trace.Summary).IsEqualTo(summary);
        await Assert.That(trace.IsProblem).IsTrue();
        await Assert.That(trace.ChangesTitle).IsEqualTo("Requested changes, not applied");
        await Assert.That(trace.Error).IsEqualTo("Why it failed.");
    }

    [Test]
    public async Task Create_BodyNotOffered_ExplainsOnlyWhenThereWasABody()
    {
        // Arrange
        var run = new CapturedRuleRun(1, RuleOutcome.Applied, [], null)
        {
            BodyOffered = false,
            BodyLimit = 4 * RuleLimits.BytesPerMiB
        };

        // Act
        var withBody = RuleTrace.Create(run, "request", "OnRequest", new CapturedBody(5_000_000, true));
        var withoutBody = RuleTrace.Create(run, "request", "OnRequest", new CapturedBody(0, true));
        var fromBeforeTheLimit = RuleTrace.Create(
            run with { BodyLimit = null }, "response", "OnResponse", new CapturedBody(300_000, true));

        // Assert
        await Assert.That(withBody.Summary).EndsWith("ran without changes");
        await Assert.That(withBody.BodyNote).Contains("4 MB").And.Contains("100 Continue").And.Contains("Rules workspace");
        await Assert.That(withoutBody.BodyNote).IsNull();
        await Assert.That(fromBeforeTheLimit.BodyNote).Contains("256 KB");
    }
}
