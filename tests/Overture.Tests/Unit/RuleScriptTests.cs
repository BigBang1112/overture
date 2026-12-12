using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Scripting;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class RuleScriptTests
{
    private static readonly RuleRequest Request = new(
        "GET", "http://example.test/path", [new CapturedHeader("Accept", "*/*"), new CapturedHeader("X-Name", "one")]);

    [Test]
    public async Task LoadAsync_CompileError_FailsWithLocatedDiagnostic(CancellationToken cancellationToken)
    {
        // Arrange
        var load = new LoadScript(4, "var x = 1;\nvoid OnRequest(Request request) { undefined(); }\n");

        // Act
        var (script, reply) = await RuleScript.LoadAsync(load, cancellationToken);

        // Assert
        await Assert.That(script).IsNull();
        await Assert.That(reply.Succeeded).IsFalse();
        await Assert.That(reply.Version).IsEqualTo(4);
        var error = reply.Diagnostics.Single(diagnostic => diagnostic.Severity == ScriptDiagnosticSeverity.Error);
        await Assert.That(error.Id).IsEqualTo("CS0103");
        await Assert.That(error.Line).IsEqualTo(2);
        await Assert.That(error.Column).IsEqualTo(35);
    }

    [Test]
    public async Task LoadAsync_HookWithWrongSignature_FailsWithSignatureHint(CancellationToken cancellationToken)
    {
        // Arrange
        var load = new LoadScript(1, "int OnRequest(string url) => 0;");

        // Act
        var (script, reply) = await RuleScript.LoadAsync(load, cancellationToken);

        // Assert
        await Assert.That(script).IsNull();
        await Assert.That(reply.Diagnostics.Single().Message).Contains("void OnRequest(Request request)");
    }

    [Test]
    public async Task LoadAsync_TopLevelCodeThrows_FailsWithException(CancellationToken cancellationToken)
    {
        // Arrange
        var load = new LoadScript(1, "throw new InvalidOperationException(\"no\");\nvoid OnRequest(Request request) { }");

        // Act
        var (script, reply) = await RuleScript.LoadAsync(load, cancellationToken);

        // Assert
        await Assert.That(script).IsNull();
        await Assert.That(reply.Diagnostics.Single().Message).Contains("InvalidOperationException: no");
    }

    [Test]
    public async Task LoadAsync_NoHook_SucceedsWithoutRequestRule(CancellationToken cancellationToken)
    {
        // Arrange
        var load = new LoadScript(1, "var unused = 1;");

        // Act
        var (script, reply) = await RuleScript.LoadAsync(load, cancellationToken);

        // Assert
        await Assert.That(script).IsNotNull();
        await Assert.That(reply.Succeeded).IsTrue();
        await Assert.That(reply.HasRequestRule).IsFalse();
    }

    [Test]
    public async Task RunRequest_HookEditsHeaders_ReturnsEditsInOrder(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            var prefix = "seen";
            void OnRequest(Request request)
            {
                request.Headers["X-Name"] = $"{prefix} {request.Method} {request.Url.Host} {request.Headers["x-name"]}";
                request.Headers.Remove("Accept");
                request.Headers.Remove("Missing");
                request.Headers["X-Gone"] = null;
            }
            """;
        var (script, loaded) = await RuleScript.LoadAsync(new LoadScript(7, source), cancellationToken);
        await Assert.That(loaded.Diagnostics).IsEmpty();

        // Act
        var completed = script!.RunRequest(new RunRequestRule(3, Request));

        // Assert
        await Assert.That(completed.CallId).IsEqualTo(3);
        await Assert.That(completed.ScriptVersion).IsEqualTo(7);
        await Assert.That(completed.Error).IsNull();
        await Assert.That(completed.Edits).IsEquivalentTo(new[]
        {
            new HeaderEdit(HeaderEditKind.Set, "X-Name", "seen GET example.test one"),
            new HeaderEdit(HeaderEditKind.Remove, "Accept", null)
        });
    }

    [Test]
    public async Task RunRequest_HookThrows_ReturnsErrorWithEditsSoFar(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            void OnRequest(Request request)
            {
                request.Headers.Add("X-Before", "1");
                throw new ArgumentException("bad request");
            }
            """;
        var (script, loaded) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);
        await Assert.That(loaded.Diagnostics).IsEmpty();

        // Act
        var completed = script!.RunRequest(new RunRequestRule(1, Request));

        // Assert
        await Assert.That(completed.Error).Contains("ArgumentException: bad request");
        await Assert.That(completed.Edits.Count).IsEqualTo(1);
    }
}
