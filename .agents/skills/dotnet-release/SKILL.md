---
name: dotnet-release
description: Version, package, and publish .NET projects from GitHub Actions - NuGet packages, dotnet tools, desktop apps with Velopack, and Docker images. Use when preparing a release, bumping versions, or creating or fixing a publish workflow.
---

# .NET releases

A `v*` tag starts a release and a workflow builds it. Preparing a release doesn't include tagging or publishing, so do those only when asked.

## Versions

- Patch for compatible fixes, minor for features, major for breaking changes. Below 1.0, a minor version may break.
- Bump every package whose shipped content changed, and packages whose packed dependencies changed. Tests and tooling alone need no bump.
- Never reuse a published version. If a tag's build failed before anything was published, the tag can move to the fixed commit.
- Write the notes with the `release-notes` skill.

## Before tagging

Check for high and critical security advisories in the release PR, because normal builds only warn about them:

```sh
dotnet restore App.slnx -p:WarningsNotAsErrors=NU1901%3BNU1902
```

If it fails, update the package. When there is no fixed version, let the user decide. If the advisory doesn't affect the project, ignore only that one and say why:

```xml
<ItemGroup>
  <!-- Only affects XML parsing, which the app doesn't use -->
  <NuGetAuditSuppress Include="https://github.com/advisories/GHSA-..." />
</ItemGroup>
```

## By project type

| Type | Publish |
| --- | --- |
| Library or tool | NuGet.org through trusted publishing (OIDC, no stored API key), with symbols, README, license, and `PackageReleaseNotes` |
| Desktop app | Velopack package per platform, uploaded to a **draft** GitHub Release that a person publishes |
| Docker image | Multi-stage build, non-root user, rebuilt on a schedule for base image updates |

## Workflow rules

- Start with `permissions: contents: read` and raise it only in the job that needs it.
- Run the same checks as CI before publishing (`uses: ./.github/workflows/ci.yml`).
- Build each platform on its own runner. NativeAOT can't build for another operating system.
- Take the version from the tag. A suffix such as `-beta.1` makes a pre-release.
- Attest packages with `actions/attest-build-provenance`.
- **Smoke-test the published output**, not the build folder. Trimming and NativeAOT break things that unit tests never see.

For a NuGet package, copy [publish.yml](assets/publish.yml) to `.github/workflows/` and replace `My.Library` and its smoke test. It needs the CI workflow from the `dotnet-repo-setup` skill. Before the first release, a person has to:

1. Add a trusted publishing policy on NuGet.org with the repository owner, repository name, and `publish.yml`.
2. Set the `NUGET_USER` repository variable to their NuGet.org username.

The template gives every package the version of the tag. When packages have their own versions, take them from the project files and push only the ones that changed.

A desktop app starts like this:

```yml
on:
  push:
    tags: ["v*"]

permissions:
  contents: read

jobs:
  verify:
    uses: ./.github/workflows/ci.yml

  publish:
    needs: verify
    runs-on: windows-latest
    permissions:
      contents: write # create the draft release
      id-token: write # sign the attestation
      attestations: write
```

## Desktop apps

- Call `VelopackApp.Build().Run()` first in `Program.cs`, before any window or server starts.
- Skip update checks in copies that aren't installed.
- Download updates in the background. Install on exit or when the user chooses to restart, never during their work.
- Say in the README when builds aren't code-signed, and what warning the user will see.

## Size and startup

Use NativeAOT for small helpers and command-line tools, trimming with ReadyToRun for larger desktop apps, and a normal publish when a dependency needs reflection. Turn on `IsAotCompatible` or the AOT analyzers early, so problems show up in development.

## Before handing over

Report the versions, what was built and tested, and the steps left for a person, such as pushing the tag or publishing the draft.
