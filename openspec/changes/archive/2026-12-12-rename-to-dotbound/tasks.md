# Tasks

## 1. Attributes namespace and project

- [x] 1.1 Move the project with `git mv` (design Decision 4), and set the namespace and `RootNamespace` to `Dotbound`:
  - `Architecture.Attributes/` → `Dotbound.Attributes/`;
  - `Architecture.Attributes.csproj` → `Dotbound.Attributes.csproj`.

  Update every reference to the project and the namespace:
  - the slnx, `Core.csproj` and the five `Using Include="Architecture.Rule"` items;
  - the five `ArchitectureAnnotations.cs` files (`using Dotbound;`);
  - the `Attributes.cs` comments that name the tool.

  Verify that `dotnet build` of the solution succeeds.
- [x] 1.2 Change the reader and the writer to `Dotbound`:
  - in `Infrastructure/FactExtractor.cs`, the namespace check and `AttributesProject = "Dotbound.Attributes"`;
  - `AnnotationWriter.Namespace`;
  - the `Mcp/Tools.cs` descriptions.

  Move the test fixtures with it:
  - their 17 sources to `using Dotbound;`;
  - their csproj references to `../../../../Dotbound.Attributes/`;
  - the path rewrite in `Tests/Support.cs`;
  - the expected strings in `Tests/Sync.Tests.cs` and `Tests/Tools.Tests.cs`.

  Add a test for the spec scenario "Old namespace is not recognised": a fixture-local `Architecture.LayerAttribute` gives no layer.

  Verify that `dotnet test --project Tests` passes and that `dotnet run --project Mcp -- check <solution>` still reports the repo's own model in sync.

## 2. Tool name, build check and MCP server name

- [x] 2.1 In `Mcp.csproj`, set `PackageId=Dotbound` and `ToolCommandName=dotbound`. Then:
  - in `Mcp/BuildCheck.cs`, split `ToolId` into `PackageId = "Dotbound"` (the hint) and `Command = "dotbound"` (lookups) (design Decision 2);
  - set `_ArchToolId` to `dotbound` in `Mcp/ArchValidate.targets`, plus its header comment;
  - the error texts name `dotnet tool install Dotbound`;
  - update `Tests/BuildCheck.Tests.cs`.

  Verify that `dotnet test --project Tests` passes.
- [x] 2.2 Set the MCP server name to `dotbound`, with the informational version (design Decision 3). Verify:
  - `initialize` over stdio reports `serverInfo.name == "dotbound"` and the flake version;
  - in a scratch folder, `dotnet tool install Dotbound` from a local feed writes a manifest whose entry contains `"dotbound"`, so `install-build-check` prints no hint there.

## 3. Nix, CI and docs

- [x] 3.1 Update `flake.nix` (design Decision 5):
  - the fileset entry becomes `./Dotbound.Attributes`;
  - `pname` becomes `dotbound` / `dotbound-nupkg`;
  - `postFixup` moves the binary to `bin/dotbound`, and `meta.mainProgram` becomes `dotbound`.

  Change the workflow smoke test to `result/bin/dotbound --help`. Verify:
  - `nix build` gives a working `result/bin/dotbound`, and `nix build .#nupkg` gives `Dotbound.0.1.0.nupkg`;
  - `git diff deps.json` is empty;
  - `nix run nixpkgs#actionlint` passes.
- [x] 3.2 Install `Dotbound.0.1.0.nupkg` from a local feed into a scratch manifest. Then run `dotbound install-build-check` on a copy of `Tests/Fixtures/Shop` and `dotnet build` it. Verify that the build runs the pinned `dotbound` validation; for example, a removed role attribute fails the build with `ARCH-ModelUnclassifiedType`.
- [x] 3.3 Update README (commands, MCP config, Nix section, attribute namespace, Release section) and `CLAUDE.md` (`bin/dotbound`). Verify that the README's dotnet tool commands run as written against the local feed.
- [x] 3.4 Grep the tree, excluding `openspec/changes/archive/`, `.claude/worktrees/`, `bin/`, `obj/` and `.idea/`, for `dotnet-architecture-mcp`, `DotnetArchitecture`, `Architecture.Attributes`, `using Architecture;` and `namespace Architecture`. Verify that the only hits are the deliberate old-namespace test and the main `build-integration` spec, which archiving this change rewrites.
- [x] 3.5 Rename the solution file with `git mv` to `dotbound.slnx` and update the README reference. Verify that `dotnet build dotbound.slnx` succeeds, `dotnet run --project Mcp -- validate dotbound.slnx` reports the model in sync, and `nix build` still works.

## Workflow follow-up

- Precondition: commit and archive `pack-dotnet-tool` before archiving this change (design Decision 6).
- Update the saved Claude memory notes that name `bin/dotnet-architecture-mcp`.
- Update the local Claude Code MCP config `dotnet-arch`: it starts `dotnet-architecture-mcp` from PATH, which becomes `dotbound`.
- Optionally rename the repository.
- Archive the change after review.
