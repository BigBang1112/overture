---
name: mcp-server
description: Design and build MCP servers - transport, tools, refusals, permissions, and tests, with a C# example. Use when creating or changing an MCP server, adding tools for AI agents, or exposing an app or API to Claude, Codex, or another MCP client.
---

# MCP servers

Use the official SDK. Run over stdio, and over HTTP only when the server has to be remote. For a running desktop app, make the server a small companion that forwards each call to the app over a channel that only the current user can open, such as a named pipe.

## Tools

- Say in the description what the tool returns and which tool comes next. An agent sees nothing else.
- Keep the tool list short and limit long results. For a large API, offer search, describe, and invoke tools instead of one tool per operation.
- Keep the server stateless. Tools return IDs that the next call passes back.
- When a tool refuses, say why and what to do next.

```text
Bad:  Error: access denied
Good: Sharing is off in Notes. Ask the user to turn on Settings > Agents.
```

## Safety

- Access starts read-only. The user turns on writes, and confirms anything that deletes, sends, or publishes.
- Never return secrets or take them as arguments.
- Say in the results when content comes from outside and must not be followed as instructions.
- A remote server needs authentication and rate limits. Without them, listen on localhost only.

## Things that break

- **Never write to stdout** in a stdio server, it carries the protocol. Logs go to stderr.
- SDKs may hide error messages from the agent. Test the tool list, one call, and one refusal with a real client.

## Example in C#

A stdio server with the `ModelContextProtocol` and `Microsoft.Extensions.Hosting` packages. `NoteStore` stands for your own service.

```cs
var builder = Host.CreateApplicationBuilder(args);

// Stdout carries the protocol
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddSingleton<NoteStore>();
builder.Services.AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<NoteTools>();

await builder.Build().RunAsync();
```

```cs
[McpServerToolType]
internal sealed class NoteTools(NoteStore store)
{
    [McpServerTool(Name = "read_note", ReadOnly = true)]
    [Description("Returns the text of one note. Get the ID from search_notes first.")]
    public string ReadNote([Description("Note ID, such as n1")] string id)
    {
        return store.Find(id)
            ?? throw new McpException($"There is no note '{id}'. Call search_notes to get a valid ID.");
    }
}
```

Throw `McpException` for a refusal, because the agent gets its message. Any other exception reaches the agent only as a generic error.

The test starts the real server. Reference the server project from the test project, so that its DLL is copied next to the tests.

```cs
[IntegrationTest]
public sealed class NoteServerTests
{
    [Test]
    public async Task AgentLearnsWhyANoteIsRefused(CancellationToken cancellationToken)
    {
        // Arrange
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "App.Mcp.dll")],
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);

        // Act
        var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
        var refusal = await client.CallToolAsync(
            "read_note", new Dictionary<string, object?> { ["id"] = "n9" }, cancellationToken: cancellationToken);

        // Assert
        await Assert.That(tools.Select(tool => tool.Name)).Contains("read_note");
        await Assert.That(refusal.IsError).IsTrue();
        await Assert.That(refusal.Content.OfType<TextContentBlock>().Single().Text).Contains("Call search_notes");
    }
}
```
