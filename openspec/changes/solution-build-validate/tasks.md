# Tasks

## 1. MSBuild diagnostic output

- [ ] 1.1 Add `--format text|msbuild` (default `text`) to `validate` and `check` in `Mcp/Cli.cs`. Verify that `--help` lists it and that default output is unchanged.
- [ ] 1.2 Implement msbuild output for `validate`: one `<abs file>(<line>): error ARCH-<Rule>: <problem> -> <repair>` per drift item, with the solution path as origin when there is no file. Reuse the repair text from `Core/Validate.cs`. Verify with a test against an out-of-sync fixture that checks line shape, full paths and exit code 3.
- [ ] 1.3 Implement msbuild output for `check`: severity maps to `error`, `warning` or `message`, and exit codes are unchanged. Verify with a test against a fixture with violations.

## 2. Targets template

- [ ] 2.1 Add `ArchValidate.targets` as an embedded resource in `Mcp`:
  - hooks `AfterTargets="Build;Rebuild"` and `BeforeTargets="VSTest"`;
  - the `ArchValidate != false` condition;
  - the tool lookup: manifest first, then PATH (design Decision 3);
  - an `Exec` with `IgnoreExitCode` and `WorkingDirectory=$(SolutionDir)`;
  - a low-importance message on exit 2;
  - an `Error` on any exit other than 0, 2 or 3, with the remedy for the pinned or unpinned case.

  Verify that the resource loads in a unit test.

## 3. Install command

- [ ] 3.1 Add `install-build-check <solution>`. It rejects a missing or non-`.sln`/`.slnx` path with a non-zero exit and writes nothing. Verify with a test.
- [ ] 3.2 Write or overwrite `.architecture/ArchValidate.targets` next to the solution. Verify with a test that a stale file is replaced.
- [ ] 3.3 Create `Directory.Solution.targets` with the guarded import when it is missing. If a parent `Directory.Solution.targets` exists, prepend the `GetPathOfFileAbove` import. Verify with tests for both cases in temp directories.
- [ ] 3.4 Add the import to an existing `Directory.Solution.targets` with `XDocument` and preserved whitespace, and do nothing if it is already present. Verify with tests that comments and layout survive and that two runs leave exactly one import.
- [ ] 3.5 Look up the tool the same way as the target, manifest first and then PATH. Print the `dotnet new tool-manifest` and `dotnet tool install dotnet-architecture-mcp` hints only when neither has it, and never modify the manifest. Verify with tests: no hint with the binary on PATH, a hint and an untouched manifest without it.
- [ ] 3.6 List the written and changed files in the command output. Verify in the tests from 3.2 to 3.4.
- [ ] 3.7 Document `install-build-check`, `--format msbuild`, the tool lookup, the `ArchValidate` opt-out, and the two options for consumer Nix builds in `README.md`. Document the new command and option in `SPEC.md` §14. Verify that the documented commands match `--help`.

## 4. End-to-end verification

- [ ] 4.1 Verify that `nix build` still succeeds and produces `bin/dotnet-architecture-mcp`, and that `deps.json` is unchanged.
- [ ] 4.2 With the `nix build` binary on PATH and no manifest, in a scratch copy of the `Shop` fixture run `install-build-check`, then `dotnet build`. Verify that the build succeeds when the model is in sync, and fails with one `ARCH-*` error per drift item after the model is broken.
- [ ] 4.3 In the same scratch solution, verify that:
  - `dotnet build --no-incremental` and `dotnet test` each run the check once;
  - `-p:ArchValidate=false` skips it;
  - deleting `architecture.json` skips it with a message;
  - with the binary removed from PATH, the build fails with the install/PATH remedy.
- [ ] 4.4 Pinned path, after `publish-nuget` task 2.3: install the Nix-built tool nupkg from a local feed into the scratch manifest. Verify that the manifest's tool runs even with another binary on PATH, and that an unrestored manifest fails with the `dotnet tool restore` hint.
- [ ] 4.5 Measure the time the check adds to a solution build of this repo. Record it in `design.md` under Risks.

## Workflow follow-up

- Archive the change after review. Task 4.4 depends on `publish-nuget`; everything else can be done without it.
