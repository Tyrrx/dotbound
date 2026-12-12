# Proposal

## Why

The tool needs to be installable with `dotnet tool install` so that consumers can pin it in a tool manifest. The build check already prefers a pinned tool. Today the flake only builds a binary on PATH. Under the Nix-first rule (`CLAUDE.md`), the release package has to come from the flake, and a CI pipeline has to build it the same way and publish it to nuget.org. The version must live in one place only.

## What Changes

- `Mcp.csproj` becomes a .NET tool package:
  - `PackAsTool`, `ToolCommandName=dotnet-architecture-mcp`, `PackageId=dotnet-architecture-mcp`;
  - `RollForward=Major`;
  - description, authors, license expression and the root `README.md` as the package readme.
- The flake gets a new output, `packages.nupkg`. It builds one portable (RID-less), framework-dependent tool nupkg into `$out/`, offline, with the `version` declared in `flake.nix`. That line is the only place a version is written.
- `packages.default` stays as it is: `bin/dotnet-architecture-mcp`.
- A GitHub Actions workflow, `.github/workflows/nuget.yml`:
  - on pushes and pull requests it runs `nix build .#default .#nupkg`, and uploads the nupkg as a workflow artifact;
  - on a push to `main`, when no GitHub Release `v<flake version>` exists yet, it pushes the nupkg to nuget.org using the `NUGET_API_KEY` secret. It then creates the tag and the GitHub Release, with generated notes and the nupkg attached;
  - releasing is therefore: bump `version` in `flake.nix` and merge to `main`. Nobody types a tag.

Out of scope, to be added when needed:
- the `Architecture.Attributes` package (dropped together with the earlier `publish-nuget` change);
- MCP server package metadata (`McpServer` package type, `.mcp/server.json`, `dnx`);
- SourceLink and the repository URL in the package. SourceLink needs git history, and the repo has no remote yet;
- Nix-specific distribution such as `nix profile`, overlays or a binary cache. NuGet is the distribution channel.

## Capabilities

### New Capabilities
- `distribution`: how the tool is packed by the flake as a .NET tool, versioned, and published to nuget.org by CI.

### Modified Capabilities
<!-- none -->

## Impact

- `Mcp/Mcp.csproj`: packaging properties only. Runtime behaviour does not change.
- `flake.nix`: a new `nupkg` output that shares the existing `version` binding. Evaluation stays pure. If the fileset has to include `README.md`, it is added. `deps.json` changes only if packing needs extra packs that are not yet locked.
- New `.github/workflows/nuget.yml`, which needs the repo secret `NUGET_API_KEY`. The repository has no remote yet, so the workflow only runs once one exists.
- `README.md`: the tool install and the release steps.
