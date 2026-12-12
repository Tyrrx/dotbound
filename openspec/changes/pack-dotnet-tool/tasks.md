# Tasks

## 1. Package metadata and flake output

- [x] 1.1 Add the package properties to `Mcp/Mcp.csproj`: `PackageId` and `ToolCommandName` (`dotnet-architecture-mcp`), `RollForward=Major`, `Description`, `Authors`, `PackageLicenseExpression` (placeholder per design Open Questions), `PackageReadmeFile` plus the packed `../README.md` item. Not `PackAsTool` (design Decision 2). Verify that `nix build` still yields a working `result/bin/dotnet-architecture-mcp --help`.
- [x] 1.2 In `flake.nix`:
  - bind the existing `version` and the shared `buildDotnetModule` arguments once (design Decision 3);
  - add `./README.md` to the fileset;
  - add `packages.nupkg` with the RID-less `dotnet pack -p:PackAsTool=true` (design Decision 1).

  Verify:
  - `nix build .#nupkg` produces `dotnet-architecture-mcp.0.1.0.nupkg` offline;
  - `git diff deps.json` is empty, or `deps.json` was regenerated with `fetch-deps`;
  - `nix build` (default) still works.
- [x] 1.3 Inspect the nupkg with `unzip -l` and its `.nuspec`. Verify:
  - it is a `DotnetTool` package under `tools/net11.0/any/`, not RID-specific;
  - it contains `BuildHost-*`, `README.md`, the license expression, the description and the authors;
  - it contains no `Microsoft.Build.*.dll` beyond what the default build output already ships.

## 2. Install verification and docs

- [x] 2.1 Install the Nix-built nupkg from a local folder feed into a scratch tool manifest. Verify that `dotnet tool run dotnet-architecture-mcp validate Tests/Fixtures/Shop/<solution>` matches `result/bin/dotnet-architecture-mcp validate` on the same fixture (output and exit code).
- [x] 2.2 Start the installed tool with no arguments. Send an MCP `initialize` and a `tools/list` over stdio, and verify that the tool count matches `Mcp/Tools.cs`.
- [x] 2.3 Change `version` in `flake.nix` to `0.1.1`, temporarily, and rebuild both outputs. Verify:
  - the nupkg file name, `result/bin/dotnet-architecture-mcp` and `nix eval --raw .#nupkg.version` all report `0.1.1`;
  - no other file had to change.

  Revert afterwards.
- [x] 2.4 Document in `README.md`:
  - consumer install: a tool manifest with `dotnet tool install dotnet-architecture-mcp`, SDK 11 or newer, and the flake package as an alternative (no `nix profile`);
  - maintainer release: bump `version` in `flake.nix` and merge to `main`; CI creates the tag and Release; merging without a bump releases nothing; `nix build .#nupkg` builds the package locally; plain `dotnet pack` does not produce the tool package.

  Verify that the install commands run as written against the local feed.

## 3. GitHub Actions pipeline

- [x] 3.1 Add `.github/workflows/nuget.yml` per design Decision 5:
  - triggers: push and pull_request;
  - job `build`, read-only: install Nix, `nix build .#default .#nupkg` with a `--help` smoke test, `version` output from `nix eval`, upload-artifact;
  - job `release`, on pushes to `main` only, with `contents: write` and `concurrency: release`:
    - skip if `gh release view v$VERSION` succeeds;
    - download-artifact;
    - `dotnet nuget push --skip-duplicate`;
    - `gh release create --target $GITHUB_SHA --generate-notes`, with `--prerelease` for versions that contain `-`.

  Verify that `actionlint` passes (`nix run nixpkgs#actionlint`).
- [x] 3.2 Run the release job's shell steps locally, with `gh` stubbed by a script that records its calls and `dotnet nuget push` aimed at a local folder source. Verify:
  - with no Release, the package is pushed first, then `gh release create v0.1.0` is called with the nupkg;
  - a repeated run where the package already exists still reaches `gh release create`;
  - with `gh release view` succeeding, nothing is pushed or created;
  - a `0.2.0-beta.1` version passes `--prerelease`.
- [x] 3.3 Document the `NUGET_API_KEY` secret (scoped to the `dotnet-architecture-mcp` package and the push permission only) in the README release section.

## Workflow follow-up

- Add a GitHub remote and the `NUGET_API_KEY` secret.
- Confirm the license and the authors.
- Check that the package ID is free on nuget.org.
- Then watch the first CI run on a branch. Merging to `main` releases `v0.1.0`, so confirm the license and the package ID before that.
- Archive the change after review.
