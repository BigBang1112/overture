# Overture plan

Overture is a Fiddler alternative for Windows, macOS, and Linux. It uses .NET 11 and Avalonia. See the [README](README.md) for features and setup.

## Architecture

| Project | Role |
| --- | --- |
| `Overture.Desktop` | Avalonia UI for capture, inspection, settings, and rules. Hosts agent access. |
| `Overture.Proxy` | Loopback HTTP/1.1 proxy using `System.IO.Pipelines`. Uses the same engine over `SslStream` for inspected HTTPS. |
| `Overture.Scripting` | Shared `.csx` API and Roslyn compilation for the editor and worker. |
| `Overture.Scripting.Worker` | Runs enabled rules in a separate process with the user's permissions. |
| `Overture.Cli` | Provides `overture mcp` over stdio and `overture captures list`, `get`, and `wait` for shell clients. |
| `Overture.Contracts` | Shared capture models and IPC messages. |
| `Overture.Demo` | Records the README's demo GIFs and renders the repository's social preview, off screen, with `dotnet run --project tools/Overture.Demo -- docs`. Needs curl and ffmpeg, and ports 8866 and 3000 free. |

The desktop starts the proxy, which starts the worker when rules are enabled. Child processes use framed stdin/stdout messages and send diagnostics to stderr. Keep captured traffic and credentials out of logs. Stream bodies to per-run files and load them on demand. Keep finished captures across runs only if the user opts in, in the same folders, and delete them when the user clears the list or opts out. If the event queue fills, report dropped events and keep forwarding traffic.

Keep HTTPS inspection opt-in, validate upstream certificates normally, and tunnel excluded hosts. The user can list exact host names, without wildcards, whose invalid certificates are accepted. Show the certificate's problem on each of their requests. Let the platform TLS provider negotiate each side independently. Report the protocol and cipher suite. Report the negotiated key exchange group only if it can be verified.

Validate rule edits before applying them. On failure or timeout, forward the original message and show the outcome in the capture's rule trace.

## Desktop and agent access

Keep capture controls, the request list, and a resizable inspector together. Preserve selection when switching views in a narrow window. Follow the system theme by default and use WCAG AA contrast in both themes. Use [Reuniverse](https://bigbang1112.github.io/reuniverse/) as a visual reference.

The CLI connects to the running desktop over current-user-only IPC. Capture access, agent control, and rules access start off and are checked on every call. Use the same redactor for agent sharing, HAR export, and copied summaries. Preview what gets shared or exported, and label captured content as untrusted in tool results. Apply agent script proposals only after the user reviews and approves the diff.

## Build and release

- Target `net11.0` and C# 15. Use central package versions, committed lock files, and a 72-hour NuGet cooldown for automatic version selection. Builds only warn about dependency advisories, so a new one can't break code nobody touched. A release tag fails on high and critical ones.
- Keep nullable checks and build analyzers enabled. Use one handwritten C# type per file and match namespaces to folders. CI checks formatting with `dotnet format whitespace` and code style with `dotnet format style`. Git stores LF and checks out the line endings of the OS.
- Run TUnit on Windows, macOS, and Linux. Keep unit tests in-process and use loopback servers and test-only trust for integration tests. CI runs for pull requests, `main`, and release tags. macOS runners only run for release tags and manual Publish runs. CI requires 75% line coverage, including the proxy.
- Publish self-contained builds on each OS. Use NativeAOT for the proxy and CLI, and trimming and ReadyToRun for the desktop and rules worker. Smoke-test published builds with [tests/smoke-test.ps1](tests/smoke-test.ps1).
- Version tags build attested Velopack packages and upload them to a draft GitHub Release for manual publication. Installed builds can use stable releases for updates. Apply updates on exit or when the user chooses to restart.

## Follow-ups

- Pursue Windows signing through SignPath.
- Add a public API analyzer once the versioned `.csx` API is stable.
- Defer HTTP/2 and HTTP/3 inspection, WebSocket inspection, and system-wide proxy setup.
- Consider opt-in loopback MCP over Streamable HTTP if needed, with per-request authentication and host and origin validation.
