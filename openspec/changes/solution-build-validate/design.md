# Design

## Context

- The CLI (`Mcp/Cli.cs`) already has `validate` and `check`, with exit codes 0, 1, 2 and 3.
- `ValidationResult` carries `Drift` (violations with `File`/`Line`) and `Fixes` (`DriftFix` with `Tool` and `At`). This is enough for one diagnostic per item.
- Spikes run on SDK 11.0.100, each with a throwaway solution:
  - `.slnx` builds import `Directory.Solution.targets`.
  - Single-project builds skip it.
  - `--no-incremental` runs `Rebuild`, not `Build`.
  - `dotnet test` does **not** run the solution-level `Build`. In Microsoft.Testing.Platform mode it runs `_MTPBuild` on the solution.
  - `after.X.sln.targets` (sic, for a `.slnx`) is imported as well, but this is undocumented.

## Goals / Non-Goals

**Goals:**
- One validation per `dotnet build`, `rebuild` and `test` of the solution, with every drift item reported as a separate error.
- The install command edits a user file in exactly one place.
- Running the install command again is the upgrade path.

**Non-Goals:**
- Incremental skipping, such as a stamp file over `@(Compile)`. Add it only if the build feels slow.
- Checking this repository itself during its own build. That avoids bootstrapping the tool with itself; this repo does not run the install command.
- `dotnet test` in VSTest mode (obsolete). Only Microsoft.Testing.Platform mode is supported.

## Decisions

### 1. Hook points: `AfterTargets="Build;Rebuild;_MTPBuild"`
Verified by spike: each invocation runs the target exactly once.
- `dotnet test` is supported only in Microsoft.Testing.Platform mode (`global.json` `test.runner`). It runs `_MTPBuild` on the solution, and a failure there stops the run before any test executes.
- VSTest mode is not supported; it is considered obsolete. It would need `BeforeTargets="VSTest"`.
- Alternative: a per-project anchor target. Rejected, because it depends on which project is built and runs more than once in multi-project builds.

### 2. `Directory.Solution.targets` plus an import of a tool-owned file
- The logic lives in `.architecture/ArchValidate.targets`, which the tool owns and overwrites.
- The user's `Directory.Solution.targets` only gets `<Import Project="$(MSBuildThisFileDirectory).architecture/ArchValidate.targets" Condition="Exists('...')" />`.
- The `Exists` guard keeps builds working when someone deletes `.architecture/`.
- Alternative: `after.X.sln.targets`, which needs no edit of a user file. Rejected, because it is undocumented for `.slnx`.
- Alternative: putting all the logic straight into `Directory.Solution.targets`. Rejected, because upgrades would then mean editing a user file.

### 3. Target body: resolve the tool, one `Exec`, then map the exit code

```
ArchManifest  = GetDirectoryNameOfFileAbove($(SolutionDir), .config/dotnet-tools.json)
                (also checks dotnet-tools.json at a directory root, like `dotnet tool` does)
ArchPinned    = manifest exists and its text contains "dotnet-architecture-mcp"
ArchCommand   = ArchPinned ? "dotnet tool run dotnet-architecture-mcp" : "dotnet-architecture-mcp"

Exec  $(ArchCommand) validate "$(SolutionPath)" --format msbuild
      WorkingDirectory=$(SolutionDir)   IgnoreExitCode=true   -> $(ArchExit)
Message (low)  when $(ArchExit) == 2   "architecture check skipped: no project declares [assembly: Layer]"
Error          when $(ArchExit) not in {0, 2, 3}
               pinned:   "... could not run (exit N). Run 'dotnet tool restore'."
               unpinned: "... not found (exit N). Install it as a dotnet tool or put
                          dotnet-architecture-mcp on PATH."
```

How the lookup works:
- The manifest check uses MSBuild property functions, `GetDirectoryNameOfFileAbove` and `File.ReadAllText(...).Contains(...)`. No JSON parsing is needed, because a substring match on the package ID is enough for a tool manifest.
- If the manifest lists the tool, there is **no** fallback to PATH. A pinned version that fails must fail loudly. Silently running a different version would hide that.

How the errors surface:
- `Exec` already turns canonical `error ARCH-...` lines on stdout into MSBuild errors, so exit 3 needs no extra `Error`: the logged errors fail the target. Exit code 3 therefore results in N diagnostics instead of one `MSB3073`.
- "Command not found" (127 on Unix shells, 9009 on cmd) falls into the "any other exit code" branch. No platform-specific detection is needed.

Other choices:
- `WorkingDirectory=$(SolutionDir)`, so `dotnet tool run` finds the manifest next to the solution or above it.
- Condition on the target: `'$(ArchValidate)' != 'false'`.

### 4. `--format msbuild` as a CLI option on `validate` and `check`
- Default `text` keeps today's output. `msbuild` prints one line per item.
- Validate: for each `Drift[i]`, combined with the matching `Fixes[i]`, print `<abs file>(<line>): error ARCH-<Rule>: <problem> -> <repair>`.
- Check: violations use their own severity (`error`, `warning`, or `message` for info).
- Paths are made absolute against the solution directory, because MSBuild and IDEs resolve relative paths against the project, not the solution.
- Items without a file use the solution path as the origin.
- Exit codes are unchanged.
- The repair text comes from the existing `DriftFix` formatting in `Core/Validate.cs`. It is reused, not duplicated, and the shared piece is extracted if needed.

### 5. Install command lives in the CLI front end (`Mcp`)
- `install-build-check <solution>` is a new Spectre command next to `check` and `validate`.
- It is a front-end and file concern and needs no model or Roslyn, so it does **not** load the solution and is not a use case in `Application`.
- The targets template is an embedded resource in `Mcp`. The tool package ID is a constant.

### 6. Editing `Directory.Solution.targets`: parse to check, insert as text
- The file is parsed with `XDocument` only to validate it and to find an existing import. A `Project` attribute ending in `.architecture/ArchValidate.targets` counts as existing, ignoring case and slash direction. If one is found, the file is not written at all, which keeps the command idempotent.
- The import line is inserted as text before the closing `</Project>`, or `<Project />` is expanded. Every other byte of the user's file is kept, and the import inherits the file's `xmlns`.
- Alternative: an `XDocument` round-trip with `PreserveWhitespace`. Rejected, because it loses whitespace at document level, for example between the XML declaration, leading comments and the root.

### 7. Parent chaining only when creating the file
- When `Directory.Solution.targets` does not exist next to the solution, walk upward to look for one.
- If one is found, the new file starts with the standard `GetPathOfFileAbove('Directory.Solution.targets', '$(MSBuildThisFileDirectory)../')` import.
- If a file already exists next to the solution, its author has already decided about chaining, so it is left alone apart from the one import.

### 8. Install hint without touching the manifest
- Use the same lookup as the target: first the manifest from the solution directory upward, then `dotnet-architecture-mcp` on PATH (search the `PATH` entries for the executable).
- Only if neither has it, print `dotnet new tool-manifest` (if there is no manifest) and `dotnet tool install dotnet-architecture-mcp`.
- The exit code stays 0, because the files were written successfully.

### 9. Nix impact (see `CLAUDE.md`)
- No new NuGet packages. `XDocument` and the property functions are part of .NET and MSBuild, so `deps.json` is unchanged.
- The embedded targets template lives in `Mcp/`, which is already in the flake fileset.
- This repo's flake builds `Mcp/Mcp.csproj` as a single project, so the solution-level target never runs in its sandbox, and this repo doesn't install the check anyway.
- Consumer solutions built by Nix run without the tool and without network. The README documents two options: `-p:ArchValidate=false` (in `dotnetFlags`), or the tool package in `nativeBuildInputs`, which puts it on PATH so the check runs in the sandbox. Whether MSBuildWorkspace works offline on already-restored projects there is unverified; see Open Questions.

## Risks / Trade-offs

- [The pinned route (`dotnet tool run` from a manifest) was verified only for its failure case: an unrestored manifest gives the `dotnet tool restore` error] → verify that the pinned tool wins over PATH once a NuGet package of the tool exists.

- [Every solution build pays for a full MSBuildWorkspace load] → opt out with `-p:ArchValidate=false`. Measure on this repo, and add a stamp-file skip later if it hurts.
  - Measured on 2026-12-12 with SDK 11.0.100 and the Nix-built tool:
    - `Shop` fixture (3 projects): a warm, no-change build goes from 0.35 s to 2.0 s.
    - This repo (6 projects): `validate` alone takes 3.4 s, against a warm no-change build of 0.37 s.
  - So the cost is a constant per build, dominated by loading the solution. It is acceptable for CI and agent loops. Tight inner loops can use the opt-out, and a stamp-file skip stays the planned mitigation.
- [`_MTPBuild` is an SDK-internal target name and may be renamed] → the e2e verification runs `dotnet test` in MTP mode. If the name changes, the check silently stops running under `dotnet test`; `dotnet build` still covers it.
- [The tool runs on net11, while consumers may use older SDKs through `MSBuildLocator.RegisterDefaults()`] → test the tool once against an SDK 8 or 9 solution before a public release.
- [A stale binary on PATH runs for repos without a manifest] → intended for Nix users, who pin through their flake. Repos that want a version pinned per repo use the manifest, which always wins.
- [`Exec` canonical-error detection also catches unrelated stdout lines that look like errors] → the tool's stdout in msbuild mode contains only diagnostics. Load diagnostics already go to stderr.
- [A user deletes the `.architecture/` folder] → the `Exists` guard on the import keeps the build working.

## Migration Plan

This is a new opt-in feature. Nothing changes for existing users until they run `install-build-check`. To roll back, delete the import line and `.architecture/ArchValidate.targets`.

## Open Questions

- Does the check work inside a consumer's Nix sandbox with the tool in `nativeBuildInputs`, that is, does MSBuildWorkspace load already-restored projects offline? This affects only the README recommendation, not the design.
