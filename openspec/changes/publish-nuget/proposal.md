# Proposal

## Why

The tool is going to have a public release. Consumers need to install the MCP server and CLI with a pinned version, using standard .NET tooling (`dotnet tool install`, `dnx`), instead of relying on a binary on PATH. The build integration in `solution-build-validate` also needs a tool that `dotnet tool run` can resolve.

## What Changes

- Package `Mcp` as a .NET tool on nuget.org:
  - `PackAsTool` and `ToolCommandName`.
  - `RollForward=Major`, so the tool keeps running on newer runtimes.
- Mark the package as an MCP server (`McpServer` package type, `.mcp/server.json`), so clients can discover it and start it with `dnx`.
- Publish `Architecture.Attributes` (netstandard2.0) as its own package.
  - Its version stays aligned with the tool, because the tool reads `Rule` members by name.
- Package metadata: license, README, repository URL, icon and SourceLink.
- A CI release workflow that packs and pushes both packages on a version tag. The nuget.org API key is stored as a CI secret.
- Documentation of the consumer setup:
  - the tool manifest,
  - an MCP config using `dotnet tool run`,
  - the attributes package reference.

## Capabilities

### New Capabilities
- `distribution`: how the tool and the attribute library are packaged, versioned and installed by consumers, both as a .NET tool and as an MCP server.

### Modified Capabilities
<!-- none: no specs exist yet -->

## Impact

- `Mcp/Mcp.csproj` and `Architecture.Attributes/*.csproj`: packaging properties.
- Possibly `Directory.Build.props` for the shared metadata and version.
- New CI workflow, plus a nuget.org account and API key.
- `README.md`: consumer setup.
- `flake.nix` stays the dev and Nix path and is unaffected.

## Open Questions

- Are the package IDs (`dotnet-architecture-mcp`, `Architecture.Attributes`) still free on nuget.org? `Architecture.Attributes` is generic and may need a prefix.
- Versioning scheme: manual tags or MinVer / GitVersion?
- Which CI host runs the release?
