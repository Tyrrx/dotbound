# distribution Specification

## Purpose

Defines how the architecture tool (MCP server and CLI) is packed as a .NET tool by the Nix build and published to nuget.org, so consumers can install and pin it with standard .NET tooling.

## Requirements

### Requirement: Tool is installable as a .NET tool
The MCP server and CLI SHALL be packed as one .NET tool package with the package ID and command name `dotnet-architecture-mcp`. The same binary serves both front ends: no arguments starts MCP over stdio, and any argument starts the CLI.

#### Scenario: Local tool install
- **GIVEN** a repository with a local tool manifest and a feed containing the package
- **WHEN** the user runs `dotnet tool install dotnet-architecture-mcp`
- **THEN** the manifest pins the installed version
- **AND** `dotnet tool run dotnet-architecture-mcp validate X.slnx` gives the same result as the flake's binary of the same version

#### Scenario: MCP over stdio from the tool
- **GIVEN** the tool is installed
- **WHEN** it is started with no arguments
- **THEN** it serves MCP over stdio

### Requirement: Tool package is portable
The tool package SHALL be framework-dependent and not tied to a runtime identifier, so one package installs on Linux, macOS and Windows.

#### Scenario: Install on another platform
- **GIVEN** the package was built on x86_64-linux
- **WHEN** it is installed on a machine with another OS or architecture and a supported .NET SDK
- **THEN** the install succeeds and the tool runs

### Requirement: Tool runs on newer .NET runtimes
The tool SHALL run on its target runtime and on any newer major .NET runtime.

#### Scenario: Only a newer runtime installed
- **GIVEN** a machine with only a .NET runtime newer than the tool's target framework
- **WHEN** the tool is run
- **THEN** it starts without a missing-framework error

### Requirement: The flake builds the release package
The flake SHALL build the tool package offline. The `version` declared in `flake.nix` SHALL be the only place a version is written, and the package and the binary SHALL both carry it. The flake's binary output SHALL keep providing `bin/dotnet-architecture-mcp`.

#### Scenario: Nix-built package
- **GIVEN** `flake.nix` declares version `1.2.0`
- **WHEN** the flake's package output is built
- **THEN** it contains `dotnet-architecture-mcp.1.2.0.nupkg`
- **AND** the binary from the default output reports version `1.2.0`
- **AND** the build needs no network access, git history or impure evaluation

#### Scenario: Flake consumed at a release tag
- **GIVEN** Release `v1.2.0` exists
- **WHEN** a Nix user builds the flake at ref `v1.2.0`
- **THEN** the binary reports version `1.2.0`

#### Scenario: Binary output unchanged
- **WHEN** `nix build` builds the default output
- **THEN** `result/bin/dotnet-architecture-mcp` runs the tool

### Requirement: Package carries public metadata
The tool package SHALL include a description, authors, a license expression and a README.

#### Scenario: Packed metadata
- **WHEN** the package is built
- **THEN** its `.nuspec` contains a description, authors, a license expression and a readme
- **AND** the README file is inside the package

### Requirement: CI builds the package on every change
A GitHub Actions workflow SHALL build the flake's binary and package outputs through Nix on every push and pull request, and SHALL make the built nupkg available as a workflow artifact.

#### Scenario: Pull request
- **WHEN** a pull request is opened or updated
- **THEN** the workflow builds both flake outputs
- **AND** the nupkg is attached to the run as an artifact
- **AND** nothing is pushed to nuget.org

### Requirement: A new version on main is released
When a push to `main` carries a flake version for which no GitHub Release `v<version>` exists, the workflow SHALL push the nupkg to nuget.org. It SHALL then create the tag `v<version>` on that commit and a GitHub Release with generated notes and the nupkg attached.

#### Scenario: Version bump merged
- **GIVEN** the `NUGET_API_KEY` secret is set, `flake.nix` declares `1.2.0` and no Release `v1.2.0` exists
- **WHEN** the bump is pushed to `main`
- **THEN** `dotnet-architecture-mcp.1.2.0.nupkg` is pushed to nuget.org
- **AND** tag `v1.2.0` points at that commit
- **AND** Release `v1.2.0` exists with generated notes and the nupkg attached

#### Scenario: Version already released
- **GIVEN** Release `v1.2.0` exists and `flake.nix` still declares `1.2.0`
- **WHEN** another commit is pushed to `main`
- **THEN** nothing is pushed to nuget.org and no tag or Release is created

#### Scenario: Prerelease version
- **GIVEN** `flake.nix` declares `1.3.0-beta.1` and no such Release exists
- **WHEN** it is pushed to `main`
- **THEN** the package is pushed and Release `v1.3.0-beta.1` is created, marked as a prerelease

#### Scenario: Other branches
- **WHEN** a commit with an unreleased version is pushed to a branch other than `main`, or to a pull request
- **THEN** nothing is pushed to nuget.org and no tag or Release is created

#### Scenario: Re-run after a partial failure
- **GIVEN** a release run pushed the package to nuget.org but failed before creating the Release
- **WHEN** the run is re-run
- **THEN** it succeeds and creates the Release
- **AND** the package on nuget.org is unchanged
