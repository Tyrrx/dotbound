# Design

## Context

- The old names appear in these places:
  - `Mcp/BuildCheck.cs` (`ToolId`, which also feeds the install hint);
  - `Mcp/ArchValidate.targets` (`_ArchToolId`, used both for the manifest match and as the PATH command);
  - `flake.nix` (`pname`, the `bin/` rename);
  - `Mcp.csproj` (`PackageId`, `ToolCommandName`);
  - README, `CLAUDE.md`, `Attributes.cs` comments, `Tests/BuildCheck.Tests.cs`, the `nuget` workflow smoke test.
- The namespace `Architecture` appears in these places:
  - `Architecture.Attributes/Attributes.cs`;
  - the namespace check in `Infrastructure/FactExtractor.cs` (`ContainingNamespace.Name == "Architecture"`, top level);
  - `AttributesProject = "Architecture.Attributes"` in the same file, which keeps the project out of analysis and load diagnostics;
  - `AnnotationWriter.Namespace`;
  - five `Using Include="Architecture.Rule"` items;
  - five `ArchitectureAnnotations.cs` files in this repo;
  - `Mcp/Tools.cs` descriptions and the tests;
  - 17 fixture source files, and the fixture csproj references to `../../../../Architecture.Attributes/`, which `Tests/Support.cs` rewrites.
- `pack-dotnet-tool` is implemented but not yet committed or archived. This change builds on it.

## Goals / Non-Goals

**Goals:**
- After the change, no live file (outside `openspec/changes/archive/` and the separate `.claude/worktrees/` checkout) mentions `dotnet-architecture-mcp`, `DotnetArchitecture`, namespace `Architecture` or `Architecture.Attributes`.
- `nix build` gives `bin/dotbound`, and `nix build .#nupkg` gives `Dotbound.0.1.0.nupkg`.

**Non-Goals:**
- Renaming the domain terms: `.architecture/`, `arch://`, `ARCH-<Rule>`, `ArchValidate`, `ArchitectureAnnotations.cs` (see proposal).
- Renaming the projects `Core`, `Application`, `Infrastructure`, `Mcp` or the repository. The solution file is renamed to `dotbound.slnx`; it is not part of the Nix fileset.
- Publishing `Dotbound.Attributes` as a package. That stays out of scope as in `pack-dotnet-tool`, but the project name now fits it.

## Decisions

### 1. Hard switch of the namespace, no compatibility for `Architecture`
- `FactExtractor` recognises only `Dotbound`. Nobody outside this repo uses the attributes yet.
- Alternative: recognise both namespaces for a while. Rejected: it is code for users that do not exist, and the second namespace would never be removed.

### 2. Command `dotbound`, package ID `Dotbound`
- The command equals the package ID in lower case. Users then type `dotbound` globally and `dotnet tool run dotbound` in manifests, hooks and MCP configs.
- The build check matches `"dotbound"` in the manifest JSON. That string is the command in the `commands` array, and also the manifest key, which dotnet writes in lower case. So one `_ArchToolId` is enough for both the manifest check and the PATH command.
- The install hint is built from the package ID: `dotnet tool install Dotbound`. NuGet IDs are case-insensitive, but the hint shows the canonical casing.
- So `BuildCheck` gets two constants: `PackageId = "Dotbound"` for the hint and `Command = "dotbound"` for lookups. The targets file gets the command only.
- Verified in task 2.2 against a real manifest written by `dotnet tool install`.

### 3. The MCP server name is set explicitly
- `AddMcpServer(o => o.ServerInfo = new() { Name = "dotbound", Version = <informational version> })`.
- Otherwise the SDK reports the assembly name `Mcp`, and the assembly keeps that name because the project stays `Mcp`.
- The version comes from `AssemblyInformationalVersionAttribute`, stripped of any `+<hash>` suffix, so it stays the flake's version.

### 4. Moving the project
- `git mv Architecture.Attributes Dotbound.Attributes` and rename the csproj inside it. Git then tracks the rename and keeps the history.
- Its `RootNamespace` becomes `Dotbound`.
- These move with it:
  - the references in `Core.csproj` and the slnx;
  - the fixture csproj references (`../../../../Dotbound.Attributes/`);
  - the path rewrite in `Tests/Support.cs`.
- The assembly name follows the project name, `Dotbound.Attributes`. `FactExtractor.AttributesProject` changes to match.

### 5. Nix
- In the fileset, `./Architecture.Attributes` becomes `./Dotbound.Attributes`.
- `pname` becomes `dotbound` (and `dotbound-nupkg` for the pack output).
- `executables = [ "Mcp" ]` stays, because the apphost is still named after the `Mcp` assembly. `postFixup` moves it to `bin/dotbound`, and `meta.mainProgram` becomes `dotbound`.
- `deps.json` does not change: only project references are renamed, no packages.
- The workflow smoke test becomes `result/bin/dotbound --help`. The `result-1/*.nupkg` glob still matches.
- `CLAUDE.md`'s rule changes to "The installed binary must stay at `bin/dotbound`."

### 6. Order of application
- Commit and archive `pack-dotnet-tool` first. Its archive creates `openspec/specs/distribution/spec.md`, which this change's delta modifies.
- Without that, archiving this change is refused (`openspec validate` reports it).

## Risks / Trade-offs

- [A missed occurrence keeps the old name somewhere] → the last task greps the tree for every old name, excluding the archive and the worktree.
- [The fixtures' `obj/project.assets.json` still name `Architecture.Attributes`] → they are build output; the tests restore the fixtures again. Delete the fixtures' `obj/` folders if the tests trip over stale assets.
- [A solution that already ran `install-build-check` still looks for `dotnet-architecture-mcp`] → running `install-build-check` again overwrites the targets file. Only local test solutions are affected, because nothing was released.
- [Rider's `.idea/.idea.dotnet-architecture-mcp` folder] → it is untracked IDE state named after the old solution file. Rider creates `.idea/.idea.dotbound` on the next open; the old folder can be deleted by hand.

## Migration Plan

There are no external users. In this repo, apply the change, run `dotbound install-build-check` again in any local solution that has the old check, and update the saved Claude memory notes that name `bin/dotnet-architecture-mcp`.
