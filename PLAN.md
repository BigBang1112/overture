# Overture: Cross-platform HTTP debugging proxy

A Fiddler alternative with its own UI, built with .NET 11 (STS) and Avalonia for Windows, macOS, and Linux.

## Architecture

| Project | Role |
| --- | --- |
| `Overture.Desktop` | Avalonia MVVM UI: capture controls, filterable request list, inspectors, and script editor. |
| `Overture.Proxy` | Headless loopback proxy: a socket-based HTTP/1.1 engine with `System.IO.Pipelines` for parsing and streaming. It uses the same engine over `SslStream` for inspected CONNECT tunnels. Kestrel serves only the built-in sample origin. |
| `Overture.Scripting` | Separate Roslyn worker for user-enabled `.csx` rules. |
| `Overture.Cli` | `overture mcp` helper for existing agent clients; connects to the running desktop over current-user-only IPC. |
| `Overture.Contracts` | Shared capture models and IPC messages; independent of UI and proxy implementation. |

The desktop launches the proxy and hosts the agent endpoint; the proxy starts the script worker only when rules are enabled. Child processes use framed stdin/stdout messages. Keep every request and its complete bodies until the user clears the list or closes the app: the proxy streams bodies to per-run files on disk and sends only their location, and the inspector loads them in the background, holding very large ones until asked. Bound only the event queue, mark dropped events, and never block or truncate forwarded traffic; keep headers and bodies out of logs.

**Startup and memory:** IPC frames and settings use generated `System.Text.Json` serializers, never reflection. The desktop runs on the base runtime without ASP.NET Core and loads Roslyn only when the Rules tab opens. The proxy uses workstation GC and builds with the AOT, trim, and single-file analyzers; a publish for one platform compiles it with NativeAOT. The rules worker compiles and loads code at run time, so it can never be AOT, and it shares the desktop's runtime.

## Desktop appearance

Support light and dark themes from the first desktop milestone, following the system theme by default. Use shared Avalonia theme resources.

Make Overture reminiscent of [Reuniverse](https://bigbang1112.github.io/reuniverse/): layered neutral surfaces, subtle borders, and restrained blue accents. Use monospace for technical values such as URLs and headers, and adapt the style to a desktop capture tool.

Keep capture controls, the request list, and a resizable inspector together in the Capture workspace. In narrow windows, switch between the request list and inspector without losing selection. Keep proxy configuration, HTTPS trust, and diagnostics in Settings so setup does not squeeze the live view. Add the script editor as its own workspace when it is usable, rule traces as another inspector section, and agent permissions in Settings. Put the sharing action and a **Copy** menu next to the selected capture.

Use WCAG AA contrast as the baseline in both themes: at least [4.5:1 for normal text and 3:1 for large text](https://www.w3.org/WAI/WCAG22/Understanding/contrast-minimum.html), and [3:1 for essential control and state indicators](https://www.w3.org/WAI/WCAG22/Understanding/non-text-contrast.html) against adjacent colors. Check muted labels and text on selected rows, not just primary text. Subtle borders are fine where they’re decorative, not where they’re needed to identify a control.

## Build order

1. **One HTTP request end to end.** Send a GET through the proxy to a local test server. TUnit verifies the unchanged response and a capture event over real IPC; an Avalonia smoke test shows method, URL, and status. No HTTPS, body inspector, or scripting yet.
2. **Capture and tunnel.** First verify that plain HTTP and HTTPS CONNECT work on the same loopback port without decryption or a CA. Listen on a fixed loopback port, 8866 by default, so client settings keep working across runs; let users change it, and when it is taken, say so instead of silently picking another. Then add filters, failure details, and an inspector with headers, raw text, and formatted JSON. Label bodies still transferring and explain why a connection was tunneled. Show listening, recording, and HTTPS inspection status separately. Offer **Copy proxy address** and **Test capture**, which sends one request to a local sample server. Pausing capture stops recording, not forwarding.
   - **Timings:** Show time to first byte and download time. Show connection and TLS timings when measurable; label reused connections instead of showing zero.
   - **Windows proxy setup:** For apps that read the Windows proxy setting, show the current loopback host and port separately and link to Windows Proxy settings. Keep the explicit proxy URL as the default and don't change Windows settings automatically.
   - **Diagnostic logs:** Use structured .NET logging (`ILogger`) for startup, shutdown, child-process and IPC failures, and dropped capture counts. Keep size-limited, rotating logs locally and offer **Open log folder**. Send child-process diagnostics to stderr so stdout carries only protocol messages. Keep captured URLs, headers, bodies, and credentials out of diagnostics, including exception details. Log writes must not block traffic forwarding.
3. **HTTPS inspection with one-time setup.** Guide users through trusting Overture’s local CA when they first configure capture. Once enabled, inspect HTTPS from configured clients without repeated prompts. If setup is skipped or a host is excluded, tunnel without decrypting. Provide CA removal instructions and validate upstream certificates normally.
4. **C# rules.** Test one header edit, then add `OnRequest` and `OnResponse` hooks and bounded body edits. Use [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) with TextMate highlighting and Roslyn diagnostics/completion against the worker’s script API. Keep the last valid script on a failed save. Validate all edits before applying any; forward the original message on invalid edits, failure, or timeout, and discard late results. The worker is not a sandbox. Revisit Monaco if built-in diffs justify a WebView.
   - **Rule traces:** In the inspector, show which script version ran, what it changed, and whether an error or timeout caused the original message to be forwarded. Keep captured headers and bodies out of app logs.
5. **MCP.** First add redaction, sharing, and a **Copy** menu on the selected capture: raw request, raw response, cURL, and a redacted summary for pasting into chats and bug reports. Then add the desktop's IPC endpoint and the `overture mcp` helper as a thin layer over it. Verify with a real MCP client that an agent can launch the helper, inspect a shared capture, and pause/resume recording.
6. **Release.** Package and smoke-test builds on Windows, macOS, and Linux, and ship `overture` next to the desktop app. Publish on each OS, because NativeAOT can't cross-compile: `dotnet publish src/Overture.Desktop -c Release -r <rid>` bundles a trimmed, ReadyToRun-compiled runtime for the desktop and the rules worker and puts the NativeAOT proxy beside them. Trimming keeps whole the assemblies rules scripts compile against, plus Roslyn and the worker. ReadyToRun costs about 20 MB zipped but more than halves the time to the window and to the first rules compile. Publish `overture` with NativeAOT. Package debugging symbols and translated resources stay out.

   Ship only this self-contained publish, so each release, .NET patches included, is exactly what was tested. Update it with [Velopack](https://velopack.io) delta packages from GitHub Releases or a static host. Download in the background and apply on the next start or **Restart to update**, never mid-capture. Releases are unsigned, so SmartScreen and Gatekeeper warn on first launch; the download page shows how to open the app anyway. Updates rely on HTTPS and Velopack's package hashes, so only CI publishes releases, with [GitHub artifact attestations](https://docs.github.com/en/actions/security-for-github-actions/using-artifact-attestations). If the project becomes open source, apply to the [SignPath Foundation](https://signpath.org) for free Windows signing.

**Post-quantum TLS:** Prefer [hybrid TLS 1.3 key agreement](https://datatracker.ietf.org/doc/html/rfc10024), such as `X25519MLKEM768`, wherever the platform TLS provider and peer support it. Inspected HTTPS negotiates independently on the client and upstream connections. Otherwise use supported classical TLS with unchanged certificate validation. Keep compatible certificates, leave CONNECT tunnels untouched, and do not implement custom cryptography or change system-wide TLS policy. .NET 11's `SslStream` does not report the negotiated key-exchange group, so Overture shows the protocol and cipher suite of each side and states that post-quantum key agreement can't be confirmed; hybrid groups are still used whenever the platform provider offers them by default.

## Stateless MCP

Use the [C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) over [stdio](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/stdio). No built-in chat, model API key, or MCP HTTP port is required.

- **Endpoint:** The helper connects to the desktop, which holds captures, sharing, and permissions; the proxy stays a private child process. Use a `CurrentUserOnly` named pipe (a Unix domain socket on macOS and Linux) with `ProxyFraming` and a version handshake. Allow one desktop instance per user. If the desktop isn't running, tools say so; the helper doesn't launch it. Same-user access is the trust boundary: permissions limit agents, not malware running as the user.
- **Sharing:** In Settings, choose what agents can see: nothing (default), captures the user shares, or all captures. Users can share several selected captures at once. Each share has a detail level: summary (default), with headers, or with headers and a text body capped at 16 KB. Always redact values of credential headers, cookies, and query or JSON fields with secret-like names, keeping their names. The preview says that redaction covers known fields, not every secret.
- **Redaction:** Use one redactor for MCP and the redacted summary in the **Copy** menu, with extra secret names from Settings. Preview the output, and test that both paths omit the same fields.
- **Read tools:**
  - `list_captures` filters by host, status class, method, and newer-than ID, with a limit and paging.
  - `get_capture` explains when a capture was cleared.
  - `get_capture_status` reports the address, listening, recording, HTTPS inspection, sharing level, and agent control.
  - Optionally, `wait_for_capture` waits up to 60 seconds for the next matching capture.
  - Mark read tools read-only, and return structured output with a text fallback. Label captured content as untrusted data, since bodies may contain text written to instruct an agent.
- **Control:** With **Allow agent control** on (off by default), `set_recording` pauses or resumes recording, and `show_capture` selects a shared capture. These use the same command handlers as the UI. No request replay, script execution, or changes to proxy settings or sharing.
- **State:** Check permissions on every call, so revoking takes effect on the next one. No MCP session state; restarting the helper leaves app state and captures intact.
- **Desktop UI:** Show recent agent activity in the app, never in logs. Add **Connect an agent** in Settings with the helper path and copyable client setup.
- **CLI:** The same `overture` binary can offer `overture captures list --json` for agents that only run shell commands.

## Verification and follow-ups

**C#:** Target `net11.0` with [C# 15](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/language-versioning) by default; avoid `latest` or `preview`. Use spans for synchronous IPC frame parsing and `field`-backed properties for simple validation. Consider [closed hierarchies or unions](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new) for exhaustive handling of internal command results without changing the IPC format. Keep the `.csx` language level consistent between editor and worker; SDK file-based `#:package` directives are not part of the script API.

**NuGet:** Pin a stable .NET 11 SDK in `global.json`, centralize non-floating versions in `Directory.Packages.props`, and commit [lock files](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files#locking-dependencies) for app and test entry points. Run `dotnet restore --locked-mode` in CI. Keep [NuGet Audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) on for direct and transitive dependencies; fail restore on high and critical advisories (`NU1903`/`NU1904`), leaving lower severities visible as warnings.

**Update cooldown:** Set [NuGet 8 `minPublishAgeHours="72"`](https://learn.microsoft.com/en-us/nuget/consume-packages/minimum-package-publish-age) on nuget.org in the repository’s `nuget.config`. It delays automatic version selection, not restores or explicit pins. Apply the same cooldown in any dependency update bot that writes exact versions, and allow reviewed explicit pins for urgent fixes.

**CI baseline:** Enable nullable reference types and .NET analyzers. Set [`TreatWarningsAsErrors`](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/compiler-options/errors-warnings#treatwarningsaserrors) so compiler warnings, including nullable warnings, fail local and CI builds. Keep style-only diagnostics advisory in the shared `.editorconfig`. Build and run [TUnit](https://tunit.dev/docs/intro/) via Microsoft.Testing.Platform on Windows, macOS, and Linux.

**C# layout:** Follow [Microsoft’s C# conventions](https://learn.microsoft.com/en-us/dotnet/csharp/fundamentals/coding-style/coding-conventions): four spaces (no tabs), Allman braces, and one statement or declaration per line. Leave blank lines between methods and logical steps; wrap long expressions at natural breaks. In `.editorconfig`, use [`csharp_new_line_before_open_brace = all`](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/style-rules/csharp-formatting-options) set `csharp_preserve_single_line_statements` to `false`, and set `csharp_preserve_single_line_blocks` to `true` so simple auto-properties stay on one line, such as `public int Port { get; set; }`. Put accessors with bodies, and all other blocks, on their own lines. Apply formatting with [`dotnet format whitespace`](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-format).

**Class design:** Use one handwritten C# type per file, including records and test helpers. Namespaces must match the project root namespace and folder path. Generated code is exempt. Declare non-static concrete classes `sealed` by default. Leave a class open only when it is a deliberate extension point or a framework needs to subclass it.

**Build-blocking analyzers:** Use stable package versions compatible with the .NET 11 SDK and mark analyzer package references `PrivateAssets="all"`.

- **.NET SDK:** [CA1416](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca1416) for unguarded platform-specific APIs, [CA2000](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca2000) for undisposed objects, [CA2012](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca2012) for `ValueTask` misuse, [CA2016](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca2016) for missed cancellation forwarding, and [CA2022](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca2022) for unchecked partial stream reads.
- **Threading:** Add `Microsoft.VisualStudio.Threading.Analyzers` as a build-only dependency and enforce [VSTHRD002](https://microsoft.github.io/vs-threading/analyzers/VSTHRD002.html) to catch synchronous waits on async work.
- **Tests:** Enforce TUnit’s [built-in analyzer for unawaited assertions](https://tunit.dev/docs/assertions/awaiting/) so tests cannot silently skip their assertions.
- **MCP stdout:** Use [BannedApiAnalyzers](https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/Microsoft.CodeAnalysis.BannedApiAnalyzers/Microsoft.CodeAnalysis.BannedApiAnalyzers.md) in the helper to ban `Console.WriteLine`. Send logs to stderr so stdout carries only MCP messages.
- **Targeted rules:** Use [Meziantou.Analyzer](https://github.com/meziantou/Meziantou.Analyzer) selectively: `MA0240` for one type per file, `MA0001` for explicit string comparisons, and `MA0009` for regex timeouts if capture filters support regex. Add [PublicApiAnalyzers](https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/PublicApiAnalyzers/PublicApiAnalyzers.Help.md) once the versioned `.csx` API is stable, scoped to that public API.

Split tests into `Unit` and `Integration` folders, marked `[UnitTest]` or `[IntegrationTest]` so either set runs alone with `--treenode-filter "/*/*/*/*[Category=Unit]"`. Unit tests exercise one type in the test process, may use temp files, and never start processes, open network connections, or read system stores. Name them `Method_Scenario_ExpectedResult`, such as `TryParseArguments_OptionWithoutValue_ReturnsFalse`, and lay them out as Arrange, Act, Assert; a convention test enforces the categories and the naming. Integration tests keep descriptive sentence names. Reuse a loopback test server for streaming, cancellation, and TLS with test-only trust; integration tests should not depend on external websites. Test script failure recovery and MCP opt-in and revocation. Verify hybrid negotiation on each TLS connection where supported, and test classical compatibility. Report the negotiated group only when it can be verified; TLS 1.3 alone does not establish post-quantum support. Smoke-test packaged builds on all three platforms. Measure coverage with Microsoft code coverage, including the proxy child process:

```
dotnet test --solution Overture.slnx -c Release --coverage --coverage-output-format cobertura --coverage-output coverage.cobertura.xml --coverage-settings tests/Overture.Tests/coverage.config --results-directory TestResults
dotnet tool run reportgenerator -reports:TestResults/coverage.cobertura.xml -targetdir:TestResults/coverage-report
```

CI publishes the report on every platform and fails below 75% line coverage, a floor against regressions rather than a target. Changing the system trust store stays untested because it prompts and alters the user's real store; tests use a fake and cover only the read-only check.

Defer redacted HAR export, persistent history, HTTP/2 and HTTP/3 inspection, WebSocket inspection, and system-wide proxy setup. If needed, add optional loopback [Streamable HTTP](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http) with per-request authentication and host/origin validation.

