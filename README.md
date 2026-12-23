# Overture

Overture is an HTTP debugging proxy for Windows, macOS, and Linux, built with .NET and Avalonia.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/demo-dark.gif">
  <img src="docs/demo-light.gif" alt="Overture capturing a game backend's API traffic, inspecting headers, JSON and image bodies, showing a response answered by a C# rule, filtering requests, and writing a rule with suggestions.">
</picture>

## Features

- HTTP/1.1 capture and opt-in HTTPS inspection
- Optional capture history that survives restarts
- Capture search with highlighted header and body matches
- Headers, query parameters, and timings
- Text, JSON, XML, image, and hex body views
- Edit and resend requests
- C# `.csx` rules for traffic edits and mock responses, with code completion and parameter hints
- Global and per-host latency and bandwidth limits
- Copy raw traffic, cURL commands, or redacted summaries
- Redacted HAR export with preview
- MCP capture sharing, optional agent controls, and rule proposals

## Install

Download Overture from the [latest release](https://github.com/BigBang1112/overture/releases/latest):

| Platform | Download |
| --- | --- |
| Windows (x64) | `Overture-win-x64-Setup.exe`, or `Overture-win-x64-Portable.zip` to run it without installing |
| macOS (Apple silicon) | `Overture-osx-arm64-Setup.pkg`, or `Overture-osx-arm64-Portable.zip` |
| Linux (x64) | `Overture-linux-x64.AppImage`, which needs `chmod +x` before the first start |

> [!NOTE]
> The builds aren't code-signed yet. Windows can show "Windows protected your PC", where **More info → Run anyway** starts the installer. macOS blocks the first start until you choose **Open Anyway** in **System Settings → Privacy & Security**.

Overture checks for updates automatically (default: on). You can turn that off in **Settings → Updates**.

## Usage

Set your client's HTTP proxy to `127.0.0.1:8866`, then open **Capture**. To try it without a client, use **Test capture** in **Settings → Diagnostics**.

HTTPS is tunneled by default. To inspect it, follow the certificate trust instructions in **Settings → HTTPS inspection**. If a server's own certificate is expired or wrong, add its host under **Allowed invalid certificates** there. For MCP client setup, open **Settings → Agents**.

Run only `.csx` scripts you trust.

## Build from source

Install the .NET SDK pinned in [global.json](global.json) and run these commands from the repository root.

```sh
dotnet restore Overture.slnx
dotnet build Overture.slnx --no-restore
dotnet run --project src/Overture.Desktop --no-build
dotnet test --solution Overture.slnx --no-build
```

## License

Copyright © 2026 Petr Pivoňka. Overture is licensed under [AGPL-3.0-only](LICENSE). Third-party dependencies and bundled fonts have their own licenses.
