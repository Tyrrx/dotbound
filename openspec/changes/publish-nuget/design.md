# Design

## Context

- `Mcp` is the composition root and the single binary for both front ends: no arguments starts MCP over stdio, any argument starts the CLI. It targets `net11.0`.
- `Mcp` calls `MSBuildLocator.RegisterDefaults()` and references `Microsoft.Build.Framework` with `ExcludeAssets="runtime"`.
- `Infrastructure` uses `Microsoft.CodeAnalysis.Workspaces.MSBuild` 5.3.0, whose out-of-process BuildHost ships as content files.
- `Architecture.Attributes` is netstandard2.0 with root namespace `Architecture` and has no packaging properties.
- The build is Nix-first (`CLAUDE.md`). `flake.nix` builds `Mcp/Mcp.csproj` with `buildDotnetModule`:
  - from a fileset of the project folders plus `global.json`;
  - with offline restore from `deps.json`;
  - renaming `bin/Mcp` to `bin/dotnet-architecture-mcp`.
- The nixpkgs `buildDotnetModule` script passes `-p:Version=$version` and `-p:InformationalVersion=$version` to every build. With `packNupkg = true` it runs `dotnet pack` into `$out/share/nuget/source`.

## Goals / Non-Goals

**Goals:**
- The flake builds both nupkgs, offline and with the flake's version.
- The tool package works both through `dotnet tool run` and through `dnx`.
- `nix build` (the default package) keeps producing `bin/dotnet-architecture-mcp`.

**Non-Goals:**
- A CI release workflow, and pushing to nuget.org (see proposal).
- Nix-specific consumer distribution: overlays, devShells, `nix profile`.
- SourceLink, because it needs git history.
- Renaming the `Architecture.Attributes` project or its namespace.
- Trimming, AOT or single-file publishing.

## Decisions

### 1. The flake's `version` is the only version
- `buildDotnetModule` already passes `-p:Version`, so the csproj files carry no version.
- Both nupkg derivations read the same `version` binding in `flake.nix`, so the versions match by construction.
- Alternative: MinVer from git tags. Rejected:
  - it adds a NuGet dependency, and with it a `deps.json` change;
  - it cannot see git history in the sandbox;
  - it is overridden by Nix's `-p:Version` anyway;
  - so it would be a second source of truth that Nix silently ignores.

### 2. Nupkgs as extra flake outputs; `default` stays unchanged
- Add `packages.nupkg-tool` and `packages.nupkg-attributes`. Each is `buildDotnetModule` with `packNupkg = true` for its project, sharing `version`, `src` and `nugetDeps`.
- `packages.default` stays the runnable binary.
- Alternative: `packNupkg` on `default`. Rejected: it mixes the binary and the release artefact, and every developer build pays for the pack.
- Alternative: a separate `nupkgs` derivation that packs both projects in one go. Possible, but it fights the one-project-per-call model of `buildDotnetModule`.

### 3. Tool package: `PackAsTool` + `McpServer`
- In `Mcp.csproj`:
  - `PackAsTool=true`, `ToolCommandName=dotnet-architecture-mcp`, `PackageId=dotnet-architecture-mcp`;
  - `RollForward=Major`;
  - `PackageType` = `McpServer`, following the .NET MCP server template.
- `.mcp/server.json` is packed into `/.mcp/`. It lives in `Mcp/`, which is already in the fileset.
- **Nix impact:** `PackAsTool` brings in tool-specific apphost handling (`ComputeEmbeddedApphostPaths`, shim packs). It has to be verified that `dotnet publish` in `packages.default` still emits the `Mcp` apphost. If it does not, `PackAsTool` is made conditional on packing. The binary must stay at `bin/dotnet-architecture-mcp`.

### 4. Attribute package keeps its project name
- `Architecture.Attributes.csproj` sets `PackageId=DotnetArchitecture.Attributes` and `IsPackable=true`.
- The assembly name and the `Architecture` namespace stay, so attribute recognition keeps working.

### 5. Shared metadata: only if it stays small
- License, authors and repository URL go into a root `Directory.Build.props`, which is added to the flake fileset.
- If it would only hold three properties for two projects, set them in the two csproj files instead, so the fileset doesn't need to change. Decide during implementation. Either way, `nix build` is verified.

### 6. The BuildHost must be inside the tool package
- `Workspaces.MSBuild` needs its `BuildHost-*` folders next to the tool's assemblies.
- This is verified by installing the Nix-built nupkg from a local folder feed and running `validate` against a fixture.

### 7. README in both packages
- The root `README.md` goes into the tool package. If it is packed, it must be added to the fileset.
- The attribute package gets its own short README, inside `Architecture.Attributes/`.

## Risks / Trade-offs

- [`PackAsTool` changes the Nix publish output] → verify `nix build`. The fallback is to make it conditional (Decision 3).
- [BuildHost or `Microsoft.Build.*` packed wrongly] → install from a local feed as a gate. `Microsoft.Build.*` must not be shipped, because Locator loads them from the SDK.
- [The net11 tool loads an older consumer SDK] → test with `sdk_8_0` or `sdk_9_0` from nixpkgs against a solution pinned via `global.json`. If it fails, document the minimum SDK.
- [Packing is only possible through Nix] → intended. Contributors without Nix can still run `dotnet pack` for local testing, but releases come from the flake.
- [The package IDs are already taken on nuget.org] → check before the first push. It is a one-line `PackageId` change.

## Migration Plan

Nothing to migrate. `packages.default` is unchanged for existing users.

## Open Questions

- License expression and repository URL. These are values only, needed before the first push.
