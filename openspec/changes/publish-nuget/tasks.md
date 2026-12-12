# Tasks

## 1. Attribute package

- [ ] 1.1 Make `Architecture.Attributes` packable: `PackageId=DotnetArchitecture.Attributes`, a description, license and repository URL (placeholders where still open), and a short `README.md` in the project folder. Verify with `dotnet pack` that the nuspec has the license, readme and repository URL.
- [ ] 1.2 Add `packages.nupkg-attributes` to `flake.nix` (`packNupkg = true`, the shared `version`). Verify that `nix build .#nupkg-attributes` produces `DotnetArchitecture.Attributes.<flake version>.nupkg` offline.
- [ ] 1.3 Verify that a scratch project referencing the Nix-built package from a local folder feed compiles `[assembly: Layer(...)]`, and that the attributes are absent from its output assembly.

## 2. Tool package

- [ ] 2.1 Make `Mcp` a tool: `PackAsTool`, `ToolCommandName` and `PackageId` (`dotnet-architecture-mcp`), `RollForward=Major`, the README. Verify that `nix build` (default) still produces a working `bin/dotnet-architecture-mcp`. If the apphost disappears, make `PackAsTool` conditional (design Decision 3) and verify again.
- [ ] 2.2 Add `Mcp/.mcp/server.json` and `PackageType` `McpServer`, packed into `/.mcp/`. Verify that the file is inside the nupkg.
- [ ] 2.3 Add `packages.nupkg-tool` to `flake.nix`, and extend the fileset if the README or a `Directory.Build.props` is now needed. Verify that `nix build .#nupkg-tool` produces `dotnet-architecture-mcp.<flake version>.nupkg` offline.
- [ ] 2.4 Install the Nix-built tool nupkg from a local folder feed into a scratch manifest, and run `dotnet tool run dotnet-architecture-mcp validate` against `Tests/Fixtures/Shop`. Verify that the result matches the repo build. This proves the BuildHost is packed.
- [ ] 2.5 Start the server with `dnx dotnet-architecture-mcp --add-source <local feed>`, and check over stdio that `tools/list` returns the tools. Verify the tool count matches `Mcp/Tools.cs`.

## 3. Versions and docs

- [ ] 3.1 Change the flake `version` on a scratch commit and rebuild `default`, `nupkg-tool` and `nupkg-attributes`. Verify that all three report the new version. Revert afterwards.
- [ ] 3.2 Document the consumer setup in `README.md`: the NuGet tool manifest install, an MCP config via `dotnet tool run` or `dnx`, the `DotnetArchitecture.Attributes` reference, and for Nix users the flake package as a flake input. No `nix profile`. Verify that the NuGet commands run as written against the local feed.
- [ ] 3.3 Document in `README.md` how maintainers produce the release nupkgs (`nix build .#nupkg-tool .#nupkg-attributes`). Verify that the command runs as written.
- [ ] 3.4 Run the installed tool against a solution pinned to SDK 8 or 9 (from nixpkgs) via `global.json`. Record the result in `design.md` Risks, or document a minimum SDK.

## Workflow follow-up

- Set the license and repository URL, check that the package IDs are free, add a CI release workflow that runs the flake's nupkg outputs, and push. This happens after this change, once the repository has a remote.
- Archive the change after review.
