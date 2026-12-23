---
name: dotnet-testing
description: Write, organize, and run .NET tests with TUnit on Microsoft.Testing.Platform, including filters, coverage, and test naming. Use when adding or fixing tests, setting up a test project, running dotnet test, or when a test filter or runner option is rejected.
---

# .NET testing

New projects use TUnit on Microsoft.Testing.Platform. In a project with another framework, keep that framework.

## Unit or integration

| | Unit | Integration |
| --- | --- | --- |
| Scope | One behavior, inside the test process, even if several types take part | Real process, pipe, server, browser, or packaged app |
| Allowed | Temp files | Loopback servers and test-only certificates |
| Folder and attribute | `Unit/` or a subfolder, `[UnitTest]` | `Integration/` or a subfolder, `[IntegrationTest]` |
| Name | `Method_Scenario_ExpectedResult` | A sentence, such as `AgentReadsNotesUntilAccessIsTurnedOff` |

Shared fakes and hosts go to `Support/`. Tests never call real online services by default. Live tests need an explicit opt-in.

For a new test project, copy the two attributes from [assets](assets) to `Support/` and `TestConventionTests.cs` to `Unit/`, then replace `App`. The convention test fails when a test is misplaced or misnamed.

## Example

```cs
[UnitTest]
public sealed class ReleaseClientTests
{
    [Test]
    public async Task GetLatestAsync_FeedIsDown_ReturnsNull(CancellationToken cancellationToken)
    {
        // Arrange
        using var http = Mock.HttpClient("https://example.com");
        http.Handler.OnGet("/feed.json").Respond(HttpStatusCode.BadGateway);
        var client = new ReleaseClient(http, NullLogger<ReleaseClient>.Instance);

        // Act
        var release = await client.GetLatestAsync(new Uri("https://example.com/feed.json"), cancellationToken);

        // Assert
        await Assert.That(release).IsNull();
    }
}
```

- Always `await` assertions. An assertion that isn't awaited checks nothing.
- Fake what leaves the process, such as HTTP, and use your own types as they are.
- Mock with `TUnit.Mocks` (`INoteStore.Mock()`) and `TUnit.Mocks.Http` (`Mock.HttpClient()`), in the same version as `TUnit`. Write a small fake by hand when it has to remember things, such as an in-memory store. Keep the mocking library that a project already uses.
- Test behavior a user or caller can see. For a bug, write the failing test first.
- Wait for a condition with a timeout, not for a fixed delay.
- Use `[NotInParallel("key")]` only for tests that share something real, such as a port.

## Commands

```sh
dotnet test --solution App.slnx
dotnet test --project tests/App.Tests --treenode-filter "/*/*/*/*[Category=Unit]"
dotnet test --project tests/App.Tests --treenode-filter "/*/*/ReleaseClientTests/*"
dotnet test --solution App.slnx --coverage --coverage-output-format cobertura
```

The filter path is `/assembly/namespace/class/test`. VSTest options such as `--filter`, `--collect`, and `--logger trx` don't work here.

Run the affected class while working, and the whole solution before finishing.

CI shows which code the tests don't reach. Add tests where a bug there would matter, not to get a higher percentage.
