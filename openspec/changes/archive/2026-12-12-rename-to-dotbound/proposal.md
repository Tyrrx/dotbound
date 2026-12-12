# Proposal

## Why

`dotnet-architecture-mcp` names only one front end, the MCP server. The tool is also a CLI and a build check. The name is long to type in hooks and build files, generic to search for, and does not match its attribute library (namespace `Architecture`, project `Architecture.Attributes`). A nuget.org package ID cannot be renamed once it is published, so the name has to be fixed before the first release. `Dotbound` (.NET plus bounded contexts and layer boundaries) is free on nuget.org (`Dotbound`, `Dotbound.Attributes`) and as a GitHub org.

## What Changes

- **BREAKING** (no external users yet):
  - the tool's package ID becomes `Dotbound`, and its command becomes `dotbound`;
  - the nupkg becomes `Dotbound.<version>.nupkg`;
  - the flake binary becomes `bin/dotbound`.
- **BREAKING:** the attributes move from namespace `Architecture` to namespace `Dotbound`:
  - the project `Architecture.Attributes` becomes `Dotbound.Attributes`;
  - the tool recognises attributes only in `Dotbound`;
  - annotation files it writes use `using Dotbound;`;
  - the repo's own annotations, the test fixtures and the `Rule` alias move with it.
- The build check finds the tool as `dotbound`, both in a tool manifest and on PATH. Its messages name `dotnet tool install Dotbound`. Re-running `install-build-check` upgrades an existing `.architecture/ArchValidate.targets`.
- The MCP server reports itself to clients as `dotbound`; today it reports the assembly name `Mcp`.
- The solution file becomes `dotbound.slnx`.
- README, `CLAUDE.md`, the workflow and the specs use the new names.

Kept as they are, because they describe the domain rather than the product:
- the `.architecture/` folder, `architecture.json` and the decision records;
- the `arch://` resources;
- `ArchitectureAnnotations.cs`;
- the `ARCH-<Rule>` diagnostic codes;
- the `ArchValidate` MSBuild property and targets.

The project names `Core`, `Application`, `Infrastructure` and `Mcp` and the repository name also stay. A repository rename can happen at any time; the package ID cannot.

## Capabilities

### New Capabilities
<!-- none -->

### Modified Capabilities
- `distribution`: package ID, command, nupkg name and binary path become `Dotbound` / `dotbound`. This change requires `pack-dotnet-tool` to be archived first, which creates this spec.
- `build-integration`: the build check looks up `dotbound`, and its install hints name `Dotbound`.
- `architecture-model`: the attributes are recognised in namespace `Dotbound`.

## Impact

- **Code:**
  - `Mcp/BuildCheck.cs` (`ToolId`), `Mcp/ArchValidate.targets`, `Mcp/Program.cs` (server name), `Mcp/Tools.cs` (descriptions);
  - `Infrastructure/FactExtractor.cs` (namespace check, attributes project name), `Infrastructure/AnnotationWriter.cs`;
  - `Architecture.Attributes/` renamed to `Dotbound.Attributes/` (folder, csproj, namespace);
  - every `ArchitectureAnnotations.cs`, every csproj `Using Include="Architecture.Rule"`, the solution file;
  - tests and the 3 fixture solutions.
- **Nix:**
  - the fileset entry `./Architecture.Attributes` becomes `./Dotbound.Attributes`;
  - `pname` becomes `dotbound`, the binary becomes `bin/dotbound`;
  - `deps.json` is unaffected (no package changes);
  - `nix build` is verified.
- **Docs:** README, `CLAUDE.md` (the installed-binary rule), the build-integration and distribution specs.
- **Memory:** the saved notes mention the binary path and need updating.
