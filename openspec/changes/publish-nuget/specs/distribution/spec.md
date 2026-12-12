# Spec Delta

## Purpose

Defines how consumers obtain the architecture tool (MCP server and CLI) and the attribute library from nuget.org, so that they can install them with standard .NET tooling and pin their versions.

## ADDED Requirements

### Requirement: Tool is installable as a .NET tool
The MCP server and CLI SHALL be published on nuget.org as one .NET tool package. Its command name SHALL be `dotnet-architecture-mcp`.

#### Scenario: Local tool install
- **GIVEN** a repository with a local tool manifest
- **WHEN** the user runs `dotnet tool install dotnet-architecture-mcp`
- **THEN** the manifest pins the installed version
- **AND** `dotnet tool run dotnet-architecture-mcp validate X.slnx` works after `dotnet tool restore`

#### Scenario: Same binary, both front ends
- **WHEN** the installed tool is started with no arguments
- **THEN** it serves MCP over stdio
- **WHEN** it is started with `check` or `validate`
- **THEN** it behaves as the CLI

### Requirement: Tool runs on newer .NET runtimes
The tool package SHALL run on its target runtime and on any newer major .NET runtime.

#### Scenario: Only a newer runtime installed
- **GIVEN** a machine with only a .NET runtime newer than the tool's target framework
- **WHEN** the tool is run
- **THEN** it starts without a missing-framework error

### Requirement: Package is discoverable as an MCP server
The tool package SHALL be marked as an MCP server package and SHALL include an MCP server description, so MCP clients can find it and start it with `dnx`.

#### Scenario: Start through dnx
- **WHEN** an MCP client is configured to start the server with `dnx dotnet-architecture-mcp`
- **THEN** the server starts over stdio and lists its tools

### Requirement: Attribute library is published separately
The attribute library SHALL be published on nuget.org as its own package targeting netstandard2.0. Consumers reference it from the projects they analyse.

#### Scenario: Reference from an analysed project
- **WHEN** a consumer project references the attribute package
- **THEN** it can declare `[assembly: Layer(...)]` and the role attributes
- **AND** none of the attributes appear in the consumer's compiled output

### Requirement: Tool and attribute versions are aligned
Each release SHALL publish both packages with the same version number. The tool SHALL recognise every `Rule` member of the attribute package with the same version.

#### Scenario: Matching versions
- **GIVEN** a consumer uses the tool and the attribute package with the same version
- **WHEN** an attribute uses any `Rule` member from that attribute package
- **THEN** the tool reports no annotation error for that member

### Requirement: Releases are published from version tags
Pushing a version tag SHALL build, pack and publish both packages to nuget.org with that version, without manual steps. No other push SHALL publish packages.

#### Scenario: Tag push
- **WHEN** a maintainer pushes the tag `v1.2.0`
- **THEN** version `1.2.0` of both packages is published to nuget.org

#### Scenario: Ordinary push
- **WHEN** a commit is pushed without a version tag
- **THEN** no package is published

### Requirement: Packages carry public metadata
Both packages SHALL include a license expression, a README, a repository URL and source link information.

#### Scenario: Package page
- **WHEN** a user opens either package on nuget.org
- **THEN** the README, license and repository link are shown
