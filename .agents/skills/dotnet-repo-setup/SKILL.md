---
name: dotnet-repo-setup
description: Set up or tighten a .NET repository - solution layout, PLAN.md, SDK pinning, central packages, analyzers, .editorconfig, and CI. Use when starting a new .NET project or solution, adding a project to one, or when asked for stricter code quality, even if only "create a new project" is said.
---

# .NET repository setup

Put the rules in the build before the first feature. A rule that fails the build holds for every person and agent, a rule in a document does not.

## Order of work

1. Write a short `PLAN.md` (below) and agree on it.
2. Copy [assets](assets) to the root, `ci.yml` to `.github/workflows/`. Replace `App` with the solution name.
3. Create `App.slnx`, `src/`, and `tests/`. Set `TargetFramework` or `TargetFrameworks` in each `.csproj`, because a shared `TargetFramework` makes multi-targeted projects build only that one. Run `dotnet new gitignore`.
4. Add the test project and its convention test (see the `dotnet-testing` skill).
5. Run `dotnet format whitespace App.slnx` once. Some `dotnet new` templates write a byte order mark, which the format check in CI rejects.
6. Build one working slice at a time, each with tests.

For an existing repository, add one gate at a time and keep its target frameworks and formatting.

## What the build files do

| File | Purpose |
| --- | --- |
| `global.json` | Sets the minimum SDK and accepts newer patches of it, selects Microsoft.Testing.Platform |
| `nuget.config` | Only nuget.org, ignores versions younger than 72 hours in automatic selection |
| `Directory.Build.props` | Nullable, analyzers, warnings as errors, package audit as warnings |
| `Directory.Packages.props` | All package versions in one place |
| `.editorconfig` | Style, and the analyzer rules raised to errors |
| `.gitattributes` | Git stores LF and checks out the line endings of the OS, shell scripts stay LF |
| `dotnet-tools.json` | Pinned CLI tools |

The versions inside worked together when written. Check for newer stable ones when starting a repository.

With `net11.0`, don't reference packages the shared framework already has, such as `Microsoft.Extensions.Logging.Abstractions`. Restore fails with `NU1510`.

## Splitting projects

Split by process or by dependency, not by layer:

- `App.Core` or `App.Contracts` - models, rules, and messages shared by the others. No UI or host dependencies, `IsAotCompatible`.
- `App.Desktop`, `App.Web` - the UI and its host.
- `App.Mcp` or `App.Cli` - a thin client of the running app (see the `mcp-server` skill).

Start with fewer projects. Inside a project, group folders by feature (`Rules/`, `Updates/`), not by kind (`Services/`, `Models/`).

Bigger decisions, such as trimming or a pinned download, get an XML comment in the project file that says why.

## PLAN.md

The plan records decisions, so nobody has to guess them later. Update it in the same change that alters a decision, and delete what is no longer true.

```md
# App plan

One or two sentences: what it is, who it is for, and the main technology.

## Architecture

| Project | Role |
| --- | --- |
| `App.Core` | Shared models and rules. |

How the parts talk to each other, and what must never happen (for example, secrets in logs).

## Build and release

Target framework, quality gates, test and coverage rules, how a release is made.

## Follow-ups

- Defer X until Y.
```

## Verify

```sh
dotnet format whitespace App.slnx --verify-no-changes
dotnet format style App.slnx --severity error --verify-no-changes
dotnet build App.slnx
dotnet test --solution App.slnx --no-build
```

The build misses an unnecessary `this.` (`IDE0003`), so the style check catches it. Run it without `--verify-no-changes` to fix the code.

Fix the cause of a warning. If a rule is wrong for one place, suppress it there with a comment that says why.
