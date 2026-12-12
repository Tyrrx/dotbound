# Design

## Context

The package details are in a `PropertyGroup` of `src/Mcp/Mcp.csproj`, and the README is included in that project's package there. `src/Dotbound.Attributes/Dotbound.Attributes.csproj` has no package details. `Core` references it as a project, so its DLL ships inside the tool today. `nix/package.nix` packs only `src/Mcp/Mcp.csproj`, with the source fileset `../src`, `../global.json` and `../README.md`, inside a sandbox with no `.git` directory. `nuget.yml` copies `result-1/*.nupkg` to `dist/`, pushes `dist/*.nupkg` and attaches it to the Release.

## Goals / Non-Goals

**Goals:** a second package, shared package details in one place, and a README whose commands work.

**Non-Goals:** SourceLink and a commit hash (the build has no git history), a project icon, and moving build settings such as `Nullable` or `LangVersion` into the props file.

## Decisions

- **The root `Directory.Build.props` holds only the shared package details:** `Authors`, `PackageLicenseExpression`, `PackageReadmeFile`, `RepositoryUrl`, `PackageProjectUrl`, `PackageTags`, and the README `<None Include="$(MSBuildThisFileDirectory)README.md" Pack="true" PackagePath="/" Visible="false" />`. These have no effect on projects that are never packed (Core, Application, Infrastructure, Tests). `PackageId`, `ToolCommandName` and `Description` stay in each project. The alternative, repeating the lines in each project, was rejected in review.
- **Write the URLs out literally.** No SourceLink and no `PublishRepositoryUrl`: both read git, and the commit would then differ between `dotnet pack` and the Nix build. `RepositoryType` keeps the SDK default of `git`.
- **Both packages get the same README.** It is the project's page, and its "Where the model lives" section documents the attributes. A separate README isn't worth maintaining for now.
- **One Nix derivation packs both.** The `nupkg` build phase runs `dotnet pack` once per project, with the same `-p:Version=${version}` and the same output folder. Plain `dotnet pack` packs `Dotbound.Attributes` as a normal library, so the `PackAsTool` flag stays on the Mcp invocation only. A second derivation would duplicate the restore for no gain.
- **`Dotbound.Attributes.csproj` gets `PackageId` and `Description`.** Nothing else is needed: it already targets netstandard2.0 and has no package references.
- **The README Install section gets one line:** `dotnet add package Dotbound.Attributes`. The attributes are `[Conditional]`, so the reference adds nothing to the user's assemblies.
- **CI is unchanged.** The glob `dist/*.nupkg` already picks up both packages, `--skip-duplicate` keeps re-runs safe for each, and trusted publishing covers `Dotbound*`.

## Nix impact

`Directory.Build.props` is a new root file that affects the build, so it is added to the fileset in `nix/package.nix`: `[ ../src ../global.json ../README.md ../Directory.Build.props ]`. No NuGet package is added. Restore for netstandard2.0 already runs for `Core`'s project reference, so `deps.json` should stay the same. If `nix build .#nupkg` reports a missing package, regenerate `deps.json` with `fetch-deps`. Nothing needs network or git, and `bin/dotbound` is unchanged. `nix build` and `nix build .#nupkg` are both verified.

## Risks / Trade-offs

- [The tool and the attributes package must stay in sync] → One flake version is passed to both packs. The attribute types are `[Conditional]` and read from source, so a user on a slightly different attributes version still works as long as the attribute names match.
- [The URL could go stale if the repo moves] → It is one line in `Directory.Build.props`, and the spec names it.
