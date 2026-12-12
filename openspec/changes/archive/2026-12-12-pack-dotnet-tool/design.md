# Design

## Context

- `packages.default` is `buildDotnetModule` for `Mcp/Mcp.csproj`, built offline from `deps.json` with SDK 11 (see `flake.nix`).
- In the pinned nixpkgs, the hook (`build-dotnet-module/hook/dotnet-hook.sh`) does the following:
  - it runs `restore`, `build` and `publish` once per entry of `dotnetRuntimeIds`, with `--runtime <rid>`;
  - with `packNupkg = true` it also runs `dotnet pack --no-build --runtime <rid> -p:RuntimeIdentifier=<rid>`;
  - `-p:Version` is passed only in the hook's build phase.
- The tool depends on `Microsoft.Build.Locator`, so it needs a full SDK at runtime. `Microsoft.Build.Framework` is `ExcludeAssets="runtime"`. `Workspaces.MSBuild` ships its `BuildHost-*` folders as content.
- The repository has no git remote yet.
- The earlier `publish-nuget` change (dropped in `778a3a6`) covered the same ground plus the attribute package and MCP metadata. This change keeps only the tool package and adds CI.

## Goals / Non-Goals

**Goals:**
- One portable tool nupkg from `nix build .#nupkg`, offline, carrying the `version` declared in `flake.nix`.
- `packages.default` keeps the same behaviour, and the path `bin/dotnet-architecture-mcp` stays.
- CI that builds through the flake, never through `dotnet pack` directly.

**Non-Goals:**
- Building the nupkg on more than one system. The package is portable, so `x86_64-linux` is enough.
- A Nix binary cache for CI.
- Trimming, AOT, single-file output, RID-specific tool packages.

## Decisions

### 1. A separate `nupkg` derivation instead of `packNupkg`
- `packNupkg` packs with `-p:RuntimeIdentifier=<rid>`. That gives a RID-specific tool package (for example linux-x64 only), which violates the portability requirement. It also packs the RID-specific `--no-build` output.
- Instead, `packages.nupkg` reuses the same `buildDotnetModule` arguments:
  - same `src`, `nugetDeps`, `dotnet-sdk`;
  - the hook's configure phase does the offline restore;
  - `buildPhase` and `installPhase` are replaced by one RID-less pack:
    `dotnet pack Mcp/Mcp.csproj -c Release --no-restore -p:PackAsTool=true -p:Version=$version -p:ContinuousIntegrationBuild=true -p:Deterministic=true -o $out`.
- A RID-specific restore also writes the RID-less target into `project.assets.json`, so `--no-restore` without `--runtime` should resolve.
  - If it does not, `preBuild` runs a second offline `dotnet restore Mcp/Mcp.csproj` without `--runtime`. The hook has already configured the deps.json NuGet source.
- The shared arguments are bound once in a `let`, so `default` and `nupkg` cannot drift apart.
- Alternative: an `overrideAttrs` of `default`. Rejected, because it inherits `executables`, `postFixup` and the wrapper logic, which are meaningless for a nupkg.

### 2. `PackAsTool` only on the pack command
- `PackAsTool=true` changes publish defaults, for example the apphost and tool layout. That could break the `bin/Mcp` apphost that `packages.default` wraps and renames.
- So it is passed as `-p:PackAsTool=true` by the `nupkg` derivation only.
- All other package properties live in `Mcp.csproj`, because publish ignores them:
  - `ToolCommandName`, `PackageId`, `RollForward=Major`;
  - `Description`, `Authors`, `PackageLicenseExpression`, `PackageReadmeFile`.
- Alternative: set `PackAsTool` in the csproj and verify the apphost. Rejected: more risk, and nothing gained, because releases come only from the flake.
- Trade-off: a contributor running a plain `dotnet pack` gets a library package, not a tool. Documented in the README release section.

### 3. `flake.nix` is the only place a version is written; the tag is derived
- The existing `version` binding in `flake.nix` feeds `default` and `nupkg`. The hook passes it as `-p:Version`, and the `nupkg` pack command passes it explicitly. No version in the csproj, no MinVer.
- CI reads it with `nix eval --raw .#nupkg.version` and creates the tag `v<version>` from it. The tag is output, never input, so it cannot disagree with the version.
- Evaluation stays pure. A Nix user who builds the flake at `v1.2.0` gets a binary that reports `1.2.0`.
- Alternatives:
  - **Tag as the source, passed in as `RELEASE_VERSION` with `--impure`.** Rejected: the flake at a tag would report `0.0.0-dev`, and release builds need impure evaluation.
  - **Committed version plus a hand-made tag checked by CI.** Rejected by the user: the version is written in two places.
  - **release-please.** It has the same one-place property, but adds a bot, a config and a manifest file. It can be added later and would bump the same line.

### 4. README packed from the repo root
- `PackageReadmeFile=README.md`, with `<None Include="../README.md" Pack="true" PackagePath="/" />`.
- **Nix impact:** `./README.md` joins the flake fileset. This changes the `default` source hash, but not its output.
- `deps.json` should not change: pack adds no packages, and `PackAsTool` with no RID needs no apphost or shim pack. This is verified in task 1.2. If restore asks for a pack, `fetch-deps` regenerates `deps.json`.

### 5. CI: a build job, and a release job on `main`
- `.github/workflows/nuget.yml` triggers on `push` (branches) and `pull_request`.
- Job `build` (`ubuntu-latest`, `permissions: contents: read`):
  1. `actions/checkout`;
  2. `cachix/install-nix-action`, which honours `flake.lock`;
  3. `nix build .#default .#nupkg` (the nupkg lands in `result-1`; the task fixes the exact link name), then `result/bin/dotnet-architecture-mcp --help` as a smoke test;
  4. job output `version` from `nix eval --raw .#nupkg.version`;
  5. `actions/upload-artifact` of the `.nupkg`.
- Job `release`:
  - settings: `needs: build`, `if: github.event_name == 'push' && github.ref == 'refs/heads/main'`, `permissions: contents: write`, `concurrency: release`;
  - steps:
    1. `gh release view "v$VERSION"`; if it exists, every later step is skipped;
    2. `actions/download-artifact`;
    3. `dotnet nuget push *.nupkg --source https://api.nuget.org/v3/index.json --api-key "$NUGET_API_KEY" --skip-duplicate`;
    4. `gh release create "v$VERSION" *.nupkg --target "$GITHUB_SHA" --generate-notes`, plus `--prerelease` when the version contains `-`.
- **Ordering:** nuget.org first, Release last. The Release is the "done" marker. If anything fails before it, a re-run starts again: `--skip-duplicate` makes the repeated push harmless. A Release without a package on nuget.org cannot happen.
- The release job neither builds nor needs Nix. It ships the exact bytes the build job produced. The runner's preinstalled `dotnet` is enough for `nuget push`, which does not depend on the SDK version.
- **Why two jobs:** write permission and the API key stay out of the job that runs PR code.
- **`concurrency: release`:** two quick pushes to `main` cannot both see "no Release" and race.
- **Invalid versions** such as `1.2` or `banana` already fail `dotnet pack` in the build job, so the release job adds no format check.
- Alternatives:
  - **Trigger on a published Release or on a tag push.** Rejected: the tag would be a second, hand-typed version;
  - **A draft Release that the maintainer publishes by hand.** Not needed: generated notes are enough, and a Release can be edited afterwards;
  - **DeterminateSystems installers.** Either works; cachix's installer is plain upstream Nix.

## Risks / Trade-offs

- [Pack with `--no-restore` fails after the RID-specific restore] → add a RID-less offline restore in `preBuild` (Decision 1).
- [`BuildHost-*` or `Microsoft.Build.*` packed wrongly] → install the Nix-built nupkg from a local folder feed and run `validate` on `Tests/Fixtures/Shop` (task 2.2). Locator loads `Microsoft.Build.*` from the SDK, so those must not ship.
- [`RollForward=Major` on an older consumer SDK] → the tool targets net11, so consumers need SDK 11 or newer. Document this as the minimum.
- [Code merged to `main` without a bump is not released] → intended: releasing means bumping. The README says so.
- [A version is bumped by mistake and merged] → it is published at once. NuGet versions can only be unlisted. Mitigation: bumps go through a PR to `main`, the only release trigger.
- [Merging a PR from a fork] → the release job runs on the `main` push, after review, and never on PR events.
- [Leaked API key] → the key is scoped to push this package ID only, lives only in the release job, which runs only on pushes to `main`, and the workflow does not use `pull_request_target`.
- [Package ID already taken on nuget.org] → check before the first Release. It is a one-line `PackageId` change.

## Migration Plan

Nothing to migrate: `packages.default` keeps its output. Rollback means deleting the `nupkg` output and the workflow. A published NuGet version can only be unlisted, not deleted.

## Open Questions

- License expression and authors string. Both are values only, needed before the first Release. MIT and the git author are placeholders until confirmed.
