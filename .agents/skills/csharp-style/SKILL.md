---
name: csharp-style
description: C# conventions for naming, file layout, comments, async, JSON, logging, and public libraries. Use whenever writing, editing, refactoring, or reviewing C# or Razor code, including small changes.
---

# C# style

The surrounding code and `.editorconfig` come first. Use the newest language features that the project's `LangVersion` and target frameworks allow.

## Layout and naming

- One top-level type per file, named after the type, in the folder of its namespace. Some libraries keep an interface in the file of its matching class, follow that where it exists.
- Nest a type only when it is small, private, and used by its outer type alone. Otherwise give it its own file.
- File-scoped namespaces, `using` directives on top, and only the ones the file needs.
- `var` for locals, braces on every block, a blank line between logical groups.
- Private fields in plain camelCase. Write `this.` only when a parameter or local has the same name, such as `this.field = field` in a constructor. Keep `_field` in projects that already use it.
- `internal sealed` by default. Make a type public only when another assembly needs it.
- Records for data, primary constructors when parameters are only stored, collection expressions, pattern matching, and raw strings for embedded text.
- Check for null with `is not null`, not `is { } value`, even if the expression repeats. Use a local only when repeating it is slow or could give a different result.
- Name things after what they mean to the user of the code. Avoid `Helper`, `Manager`, and `Utils` when a precise name exists.

```cs
// Bad
if (session.EndedAt is { } endedAt)
{
    Show(endedAt);
}

// Good
if (session.EndedAt is not null)
{
    Show(session.EndedAt.Value);
}
```

## Comments

Write no comment by default. Add one only where the code would confuse or mislead a reader without it, such as a hidden constraint or a workaround. Try a clearer name first.

- A change doesn't need a comment. What changed and why goes into the commit message or PR.
- Don't end a comment with a period, unless it has several sentences.
- Leave existing comments alone, unless the change makes them wrong.
- Tests may mark their parts with `// Arrange`, `// Act`, and `// Assert`.
- Public library APIs get `<summary>`. Skip it on other self-explanatory members.

```cs
// Bad: repeats the code
// Create the pipe
pipe = CreatePipe(name);

// Bad: describes the change
// Now uses a timeout instead of waiting forever
await pipe.ConnectAsync(timeout, cancellationToken);

// Good: a constraint that the code doesn't show
// Only the current user can open the pipe, so another account can't pose as the app
pipe = CreatePipe(name);
```

## Async and errors

- `CancellationToken cancellationToken` goes last and is passed on. Use `= default` only on public APIs.
- Never block with `.Result` or `.Wait()`.
- Use `ConfigureAwait(false)` in libraries that any kind of app can use. Skip it in app code and tests.
- Give external calls a timeout with a linked token source.
- Catch only what you can handle, with `when` filters. Tell cancellation by the caller apart from a timeout.
- Error messages say what happened and what to do next.

## Data and logging

- Serialize JSON through a source-generated `JsonSerializerContext`, so trimming and NativeAOT keep working.
- Treat anything from a network, file, or other process as untrusted. Limit its size and validate it at the boundary.
- Use invariant culture for text that machines read.
- Log with `[LoggerMessage]` or named placeholders, never interpolation. Keep secrets, tokens, and user content out, including exception messages that may contain them.

## Example

```cs
/// <summary>Reads the newest release from a feed. A feed that is down counts as no release, not as an error.</summary>
public sealed partial class ReleaseClient(HttpClient http, ILogger<ReleaseClient> logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<Release?> GetLatestAsync(Uri feed, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        try
        {
            return await http.GetFromJsonAsync(feed, ReleaseJsonContext.Default.Release, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is HttpRequestException ||
            (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            FeedFailed(logger, exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "Reading the release feed failed with {ExceptionType}")]
    private static partial void FeedFailed(ILogger logger, string exceptionType);
}
```

## Public libraries

- Don't drop a target framework unless asked. If an API is missing on an older one, use `#if NETx_0_OR_GREATER` with an `#else` that gives the same result.
- Set `IsTrimmable` and `IsAotCompatible`, and don't add reflection to get around their warnings.
- Accept an injected `HttpClient`, and offer an interface where users will want to mock.
- Put dependency injection in a separate `*.Extensions.Hosting` package.
- Never edit generated files, change the generator.
