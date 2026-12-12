# Proposal

## Why

Dotbound is not ready for its first nuget.org release. The model lives in attributes from `Dotbound.Attributes`, but that library ships only inside the tool, so users can't reference it. Without it they can't declare a model, and every check ends with "no model". The tool package also has no repository URL and no tags, and its README, which becomes the package page, gives the project paths from before the `src/` and `test/` restructure.

## What Changes

- `Dotbound.Attributes` is packed as its own NuGet package (netstandard2.0, no dependencies), with the same version as the tool, and released next to it.
- A new root `Directory.Build.props` holds the package details both packages share: authors, license, README, repository URL, project URL (`https://github.com/Tyrrx/dotbound`) and tags (`mcp;architecture;ddd;clean-architecture;roslyn`). These are written out by hand because the Nix sandbox has no git history to detect them from. Each project keeps its own `PackageId` and `Description`.
- `README.md`: the Run section and the self-check line use `src/Mcp` and `test/Tests`. Install adds `dotnet add package Dotbound.Attributes`.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `distribution`: "Package carries public metadata" now also requires a repository URL, a project URL and tags, for both packages. "The flake builds the release package" also builds the attributes package. "A new version on main is released" pushes both packages. A new requirement covers the attributes package.

## Impact

- New `Directory.Build.props`. Edits to `src/Mcp/Mcp.csproj`, `src/Dotbound.Attributes/Dotbound.Attributes.csproj`, `nix/package.nix` and `README.md`.
- Nix: `Directory.Build.props` is added to the source fileset in `nix/package.nix`. The `nupkg` output contains two packages. `deps.json` should stay the same, because the attributes library is already built as part of the tool. `bin/dotbound` is unchanged.
- CI: `nuget.yml` already pushes and attaches `dist/*.nupkg`, so it needs no change. nuget.org trusted publishing is set up for `Dotbound*`, which covers the new package ID.
