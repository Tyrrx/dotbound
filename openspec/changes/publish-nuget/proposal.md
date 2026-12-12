# Proposal

## Why

The tool is going to have a public release. Consumers need to install the MCP server and CLI with a pinned version, using standard .NET tooling (`dotnet tool install`, `dnx`), either instead of a binary on PATH or next to it. The build integration in `solution-build-validate` also needs a tool that `dotnet tool run` can resolve.

## What Changes

- Package `Mcp` as a .NET tool on nuget.org:
  - `PackAsTool` and `ToolCommandName`.
  - `RollForward=Major`, so the tool keeps running on newer runtimes.
- Mark the package as an MCP server (`McpServer` package type, `.mcp/server.json`), so clients can discover it and start it with `dnx`.
- Publish the attribute library (netstandard2.0) as its own package, `DotnetArchitecture.Attributes`. The project and the `Architecture` namespace stay unchanged.
  - Its version stays aligned with the tool, because the tool reads `Rule` members by name.
- The version comes from `flake.nix` and nowhere else. The release nupkgs are built by the flake (`packNupkg`), in line with the Nix-first build (see `CLAUDE.md`).
- Package metadata: license, README and repository URL. No SourceLink: it needs git history, which the Nix sandbox does not have.
- Documentation of the consumer setup:
  - NuGet: the tool manifest, an MCP config using `dotnet tool run` or `dnx`, and the attributes package reference.
  - Nix users: the flake's package as a flake input, as an alternative to the dotnet tool.

Out of scope:
- a CI release workflow and pushing to nuget.org, which follow once the repository has a remote;
- Nix-specific distribution such as overlays, consumer devShells or `nix profile`. NuGet is the distribution channel; the flake is the build.

## Capabilities

### New Capabilities
- `distribution`: how the tool and the attribute library are packaged, versioned and installed by consumers, both as a .NET tool and as an MCP server.

### Modified Capabilities
<!-- none: no specs exist yet -->

## Impact

- `Mcp/Mcp.csproj` and `Architecture.Attributes/*.csproj`: packaging properties.
- Possibly `Directory.Build.props` for the shared metadata.
- `flake.nix`: package outputs that produce the two nupkgs, and a fileset extended with any new root build files.
- `README.md`: consumer setup.

## Open Questions

- Are the package IDs `dotnet-architecture-mcp` and `DotnetArchitecture.Attributes` still free on nuget.org? Check before the first push.
- License and repository URL. Both are needed before the first push, and the repository has no remote yet.
