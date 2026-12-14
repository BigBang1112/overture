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
        "GET", "http://example.test/path", [new CapturedHeader("Accept", "*/*"), new CapturedHeader("X-Name", "one")], null);

    private static readonly RuleResponse GzipResponse = new(
        "GET", "http://example.test/path", 200, [new CapturedHeader("Content-Encoding", "gzip")], [0x1f, 0x8b]);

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
    public async Task LoadAsync_ResponseHookWithWrongSignature_NamesOnlyThatHook(CancellationToken cancellationToken)
    {
        // Arrange
        var load = new LoadScript(1, "void OnRequest(Request request) { }\nvoid OnResponse(Request request) { }");

        // Act
        var (_, reply) = await RuleScript.LoadAsync(load, cancellationToken);

        // Assert
        await Assert.That(reply.Succeeded).IsFalse();
        await Assert.That(reply.Diagnostics.Single().Message).Contains("void OnResponse(Response response)");
    }

    [Test]
    public async Task RunResponse_HookRewritesBodyText_ReturnsReplacementBody(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            void OnResponse(Response response)
            {
                response.BodyText = $"{response.StatusCode} {response.Method} {response.BodyText}!";
            }
            """;
        var (script, loaded) = await RuleScript.LoadAsync(new LoadScript(2, source), cancellationToken);
        await Assert.That(loaded.Diagnostics).IsEmpty();
        var response = new RuleResponse("POST", "http://example.test/", 201, [], "body"u8.ToArray());

        // Act
        var completed = script!.RunResponse(new RunResponseRule(5, response));

        // Assert
        await Assert.That(loaded.HasRequestRule).IsFalse();
        await Assert.That(loaded.HasResponseRule).IsTrue();
        await Assert.That(completed.Error).IsNull();
        await Assert.That(completed.Body).IsEquivalentTo("201 POST body!"u8.ToArray());
    }

    [Test]
    public async Task RunRequest_BodyChangedBackInPlace_ReturnsNoReplacement(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            void OnRequest(Request request)
            {
                request.Body![0] = (byte)'X';
                request.Body[0] = (byte)'a';
            }
            """;
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);
        var request = Request with { Body = "abc"u8.ToArray() };

        // Act
        var completed = script!.RunRequest(new RunRequestRule(1, request));

        // Assert
        await Assert.That(completed.Error).IsNull();
        await Assert.That(completed.Body).IsNull();
    }

    [Test]
    [Arguments("response.BodyText = \"x\";", "does not offer this body")]
    [Arguments("response.Body = new byte[300 * 1024];", "up to 256 KB")]
    public async Task RunResponse_BodyNotOfferedOrTooLarge_ReturnsError(
        string statement, string expected, CancellationToken cancellationToken)
    {
        // Arrange
        var source = $"void OnResponse(Response response) {{ {statement} }}";
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);
        var response = new RuleResponse("GET", "http://example.test/", 200, [], null);
        if (statement.Contains("300", StringComparison.Ordinal))
        {
            response = response with { Body = [] };
        }

        // Act
        var completed = script!.RunResponse(new RunResponseRule(1, response));

        // Assert
        await Assert.That(completed.Error).Contains(expected);
        await Assert.That(completed.Body).IsNull();
    }

    [Test]
    public async Task RunResponse_BodyTextOfCompressedBody_ReturnsError(CancellationToken cancellationToken)
    {
        // Arrange
        var (script, _) = await RuleScript.LoadAsync(
            new LoadScript(1, "void OnResponse(Response response) { _ = response.BodyText; }"), cancellationToken);

        // Act
        var completed = script!.RunResponse(new RunResponseRule(1, GzipResponse));

        // Assert
        await Assert.That(completed.Error).Contains("encoded with gzip");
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

    [Test]
    public async Task RunResponse_OriginalInFile_ReadsItAndWritesLargeReplacementToItsOwnFile(
        CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            void OnResponse(Response response)
            {
                response.Body = response.Body!.Concat("!"u8.ToArray()).ToArray();
            }
            """;
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);
        var original = Enumerable.Repeat((byte)'a', RuleLimits.InlineBodyLength + 1).ToArray();
        var originalPath = CreateOriginalFile(original);
        var folder = TestEnvironment.CreateDataDirectory();
        var response = new RuleResponse("GET", "http://example.test/", 200, [], null, originalPath, RuleLimits.BytesPerMiB);

        // Act
        var completed = script!.RunResponse(new RunResponseRule(4, response), folder);

        // Assert
        await Assert.That(completed.Error).IsNull();
        await Assert.That(completed.Body).IsNull();
        await Assert.That(completed.FileBodyLength).IsEqualTo(original.Length + 1);
        var written = await File.ReadAllBytesAsync(ReplacementFiles.PathFor(folder, 4), cancellationToken);
        await Assert.That(written.AsSpan().SequenceEqual([.. original, (byte)'!'])).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(originalPath, cancellationToken)).AsSpan().SequenceEqual(original))
            .IsTrue();
    }

    [Test]
    public async Task RunRequest_InlineOriginal_SmallReplacementStaysInlineAndLargeOneGoesToFile(
        CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            void OnRequest(Request request)
            {
                request.Body = request.Url.Query == "?large" ? new byte[300 * 1024] : "small"u8.ToArray();
            }
            """;
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);
        var folder = TestEnvironment.CreateDataDirectory();
        var small = Request with { Body = "abc"u8.ToArray(), BodyLimit = RuleLimits.BytesPerMiB };
        var large = small with { Url = "http://example.test/?large" };

        // Act
        var inline = script!.RunRequest(new RunRequestRule(1, small), folder);
        var filesAfterSmall = Directory.GetFiles(folder);
        var written = script.RunRequest(new RunRequestRule(2, large), folder);

        // Assert
        await Assert.That(inline.Body).IsEquivalentTo("small"u8.ToArray());
        await Assert.That(inline.FileBodyLength).IsNull();
        await Assert.That(filesAfterSmall).IsEmpty();
        await Assert.That(written.Body).IsNull();
        await Assert.That(written.FileBodyLength).IsEqualTo(300 * 1024);
        await Assert.That(new FileInfo(ReplacementFiles.PathFor(folder, 2)).Length).IsEqualTo(300 * 1024);
    }

    [Test]
    public async Task RunRequest_HookThrowsAfterReplacingLargeBody_WritesNoFile(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            void OnRequest(Request request)
            {
                request.Body = new byte[request.Body!.Length * 2];
                throw new InvalidOperationException("late failure");
            }
            """;
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);
        var original = Enumerable.Repeat((byte)'b', RuleLimits.InlineBodyLength + 10).ToArray();
        var folder = TestEnvironment.CreateDataDirectory();
        var request = Request with { BodyPath = CreateOriginalFile(original), BodyLimit = RuleLimits.BytesPerMiB };

        // Act
        var completed = script!.RunRequest(new RunRequestRule(1, request), folder);

        // Assert
        await Assert.That(completed.Error).Contains("late failure");
        await Assert.That(completed.Body).IsNull();
        await Assert.That(completed.FileBodyLength).IsNull();
        await Assert.That(Directory.GetFiles(folder)).IsEmpty();
    }

    [Test]
    [Arguments(true, "up to 1 MB")]
    [Arguments(false, "up to 256 KB")]
    public async Task RunResponse_ReplacementOverLimit_ReturnsErrorNamingTheLimit(
        bool hasFolder, string expected, CancellationToken cancellationToken)
    {
        // Arrange
        var (script, _) = await RuleScript.LoadAsync(
            new LoadScript(1, "void OnResponse(Response response) { response.Body = new byte[2 * 1024 * 1024]; }"),
            cancellationToken);
        var folder = hasFolder ? TestEnvironment.CreateDataDirectory() : null;
        var response = new RuleResponse("GET", "http://example.test/", 200, [], [], null, RuleLimits.BytesPerMiB);

        // Act
        var completed = script!.RunResponse(new RunResponseRule(1, response), folder);

        // Assert
        await Assert.That(completed.Error).Contains(expected);
        await Assert.That(completed.FileBodyLength).IsNull();
    }

    [Test]
    public async Task RunResponse_BodyFileMissing_ReturnsErrorWithoutRunning(CancellationToken cancellationToken)
    {
        // Arrange
        var (script, _) = await RuleScript.LoadAsync(
            new LoadScript(1, "void OnResponse(Response response) { response.Headers[\"X-Ran\"] = \"1\"; }"),
            cancellationToken);
        var missing = Path.Combine(TestEnvironment.CreateDataDirectory(), "missing.body");
        var response = new RuleResponse("GET", "http://example.test/", 200, [], null, missing, RuleLimits.BytesPerMiB);

        // Act
        var completed = script!.RunResponse(new RunResponseRule(1, response));

        // Assert
        await Assert.That(completed.Error).Contains("could not read the body");
        await Assert.That(completed.Edits).IsEmpty();
    }

    [Test]
    public async Task RunRequest_HookRespondsWithText_ReturnsAnswerAsPlainText(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            void OnRequest(Request request)
            {
                request.Respond(500, new Dictionary<string, string> { ["X-Mock"] = "1" }, "first");
                request.Respond(503, new Dictionary<string, string> { ["Retry-After"] = "5" }, "down for a bit");
            }
            """;
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);

        // Act
        var completed = script!.RunRequest(new RunRequestRule(1, Request));

        // Assert
        await Assert.That(completed.Error).IsNull();
        await Assert.That(completed.Answer!.StatusCode).IsEqualTo(503);
        await Assert.That(completed.Answer.Headers).IsEquivalentTo(
        [
            new CapturedHeader("Retry-After", "5"),
            new CapturedHeader("Content-Type", "text/plain; charset=utf-8")
        ]);
        await Assert.That(completed.Body).IsEquivalentTo("down for a bit"u8.ToArray());
    }

    [Test]
    public async Task RunRequest_HookRespondsWithBytesAndItsOwnContentType_KeepsBoth(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = """
            void OnRequest(Request request)
            {
                var headers = new[] { KeyValuePair.Create("Content-Type", "application/json"), KeyValuePair.Create("Set-Cookie", "a=1"), KeyValuePair.Create("Set-Cookie", "b=2") };
                request.Respond(200, headers, Encoding.UTF8.GetBytes("{}"));
            }
            """;
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);

        // Act
        var completed = script!.RunRequest(new RunRequestRule(1, Request));

        // Assert
        await Assert.That(completed.Answer!.Headers.Select(header => header.Name))
            .IsEquivalentTo(["Content-Type", "Set-Cookie", "Set-Cookie"]);
        await Assert.That(completed.Body).IsEquivalentTo("{}"u8.ToArray());
    }

    [Test]
    public async Task RunRequest_HookRespondsWithoutBody_ReturnsAnswerWithNoBody(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = "void OnRequest(Request request) => request.Respond(204);";
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);

        // Act
        var completed = script!.RunRequest(new RunRequestRule(1, Request));

        // Assert
        await Assert.That(completed.Answer!.StatusCode).IsEqualTo(204);
        await Assert.That(completed.Answer.Headers).IsEmpty();
        await Assert.That(completed.Body).IsNull();
        await Assert.That(completed.FileBodyLength).IsNull();
    }

    [Test]
    [Arguments("request.Respond(101);", "final status code")]
    [Arguments("request.Respond(304, null, \"x\");", "can't have a body")]
    [Arguments("request.Respond(200, new Dictionary<string, string> { [\"\"] = \"x\" });", "needs a name")]
    public async Task RunRequest_InvalidAnswer_ReturnsErrorWithoutAnswer(
        string call, string expected, CancellationToken cancellationToken)
    {
        // Arrange
        var source = $"void OnRequest(Request request) {{ {call} }}";
        var (script, loaded) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);
        await Assert.That(loaded.Succeeded).IsTrue();

        // Act
        var completed = script!.RunRequest(new RunRequestRule(1, Request));

        // Assert
        await Assert.That(completed.Answer).IsNull();
        await Assert.That(completed.Error).Contains(expected);
    }

    [Test]
    public async Task RunRequest_LargeAnswerBody_GoesToAFile(CancellationToken cancellationToken)
    {
        // Arrange
        const string source = "void OnRequest(Request request) => request.Respond(200, null, new byte[300 * 1024]);";
        var (script, _) = await RuleScript.LoadAsync(new LoadScript(1, source), cancellationToken);
        var folder = TestEnvironment.CreateDataDirectory();

        // Act
        var completed = script!.RunRequest(new RunRequestRule(5, Request with { BodyLimit = RuleLimits.BytesPerMiB }), folder);

        // Assert
        await Assert.That(completed.Answer!.StatusCode).IsEqualTo(200);
        await Assert.That(completed.Body).IsNull();
        await Assert.That(completed.FileBodyLength).IsEqualTo(300 * 1024);
        await Assert.That(new FileInfo(ReplacementFiles.PathFor(folder, 5)).Length).IsEqualTo(300 * 1024);
    }

    /// <summary>A file holding an original body, as the proxy creates one for a long body.</summary>
    private static string CreateOriginalFile(byte[] original)
    {
        var path = Path.Combine(TestEnvironment.CreateDataDirectory(), "original.body");
        File.WriteAllBytes(path, original);
        return path;
    }
}
