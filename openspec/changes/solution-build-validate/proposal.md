# Proposal

## Why

Coding agents ignore the "call validate_model after every change" instruction often enough that model drift slips through. Every agent already runs `dotnet build`, so failing the solution build on drift enforces the model for any agent, with no need for agent-specific hooks.

## What Changes

- New solution-level MSBuild target that runs `dotnet tool run dotnet-architecture-mcp validate $(SolutionPath)` after `Build` and `Rebuild` and fails the build on drift (exit 3).
- The target lives in a tool-owned file, `.architecture/ArchValidate.targets`. It is imported from `Directory.Solution.targets` next to the solution. A spike showed that `.slnx` builds import `Directory.Solution.targets` and that single-project builds skip it.
- New CLI command `install-build-check <solution>`:
  - It always rewrites `.architecture/ArchValidate.targets`, so running it again upgrades the file.
  - It creates `Directory.Solution.targets`, or adds the `Import` line to an existing one. It is idempotent.
  - If a parent `Directory.Solution.targets` exists, the new file imports it, so it is not shadowed.
  - It prints a `dotnet tool install` hint when the local tool manifest lacks the tool. It does not install the tool itself.
- Target behaviour:
  - The opt-out is `-p:ArchValidate=false`.
  - A missing `architecture.json` (exit 2) skips the check.
  - If the tool has not been restored, the build fails with a clear "run dotnet tool restore" message.
- Optional: `--format msbuild` on `validate` and `check`. It prints each drift item as a canonical MSBuild error (`file(line,col): error ARCH-<Rule>: ...`), so IDEs and agents see one error per item instead of a single MSB3073.

Out of scope:
- A Roslyn analyzer plus source-generated model manifest. It was discussed as a later option.
- Running `check` in the build. That stays in CI.
- An uninstall command.
- An MCP twin of the install command.

## Capabilities

### New Capabilities
- `build-integration`: enforcing the architecture model during `dotnet build` of a solution, and installing that enforcement into a solution through the CLI.

### Modified Capabilities
<!-- none: no specs exist yet -->

## Impact

- `Mcp/Cli.cs`: new `install-build-check` command, and optionally the `--format msbuild` output.
- New embedded template for `ArchValidate.targets`.
- Consumer repos: `Directory.Solution.targets` and `.architecture/ArchValidate.targets` are written.
- Depends on the tool being installable as a .NET tool. That is covered by the `publish-nuget` change; until then, use a local feed.
- This repo: disable the check here at first (`ArchValidate=false`) to avoid bootstrapping the tool with itself.

## Open Questions

- Does `dotnet test X.slnx` run the solution-level `Build` target? Spike this with a real test project.
- Is `--format msbuild` part of this change or a follow-up?
- Should this repo check itself, using the dev-shell binary?
- Does `Microsoft.Build.Locator` in a net11 tool load consumer SDKs 8 and 9 correctly?
