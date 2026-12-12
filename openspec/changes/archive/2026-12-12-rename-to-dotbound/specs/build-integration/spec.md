# Spec Delta

## MODIFIED Requirements

### Requirement: Tool lookup prefers the pinned tool, then PATH
If a local tool manifest, found from the solution directory upward, lists the `dotbound` tool, the build check SHALL run that pinned tool. Otherwise it SHALL run `dotbound` from PATH.

#### Scenario: Tool in the manifest
- **GIVEN** the manifest lists the tool and it is restored, and a different version is also on PATH
- **WHEN** the user builds the solution
- **THEN** the manifest's version runs

#### Scenario: Binary on PATH only
- **GIVEN** no manifest lists the tool and `dotbound` is on PATH, for example from the flake
- **WHEN** the user builds the solution
- **THEN** the binary from PATH runs

### Requirement: Missing tool fails with a clear message
When the tool cannot be run, the build SHALL fail with a message that names how to fix it: `dotnet tool restore` when the manifest lists the tool, otherwise installing it as a dotnet tool (`dotnet tool install Dotbound`) or putting `dotbound` on PATH.

#### Scenario: Tool in the manifest but not restored
- **GIVEN** the manifest lists the tool but `dotnet tool restore` has not been run
- **WHEN** the user builds the solution
- **THEN** the build fails
- **AND** the error message contains `dotnet tool restore`

#### Scenario: Tool nowhere
- **GIVEN** no manifest lists the tool and it is not on PATH
- **WHEN** the user builds the solution
- **THEN** the build fails
- **AND** the error message names `dotnet tool install Dotbound` and PATH as remedies

### Requirement: Install command reports what it did
The install command SHALL list every file it created or changed. When the tool is neither listed in a local tool manifest nor on PATH, it SHALL print the `dotnet tool install Dotbound` command needed. It SHALL NOT install the tool or change the manifest itself.

#### Scenario: Binary on PATH
- **GIVEN** no manifest lists the tool but `dotbound` is on PATH
- **WHEN** the install command runs
- **THEN** it prints no install hint

#### Scenario: Tool missing from the manifest and PATH
- **GIVEN** no `.config/dotnet-tools.json` lists the tool and it is not on PATH
- **WHEN** the install command runs
- **THEN** it prints the files it wrote
- **AND** it prints the `dotnet tool install Dotbound` command
- **AND** `.config/dotnet-tools.json` is not created or modified
- **AND** it exits with code 0

#### Scenario: Solution not found
- **WHEN** the install command runs with a path that is not an existing `.sln` or `.slnx`
- **THEN** it prints an error
- **AND** it exits with a non-zero code
- **AND** it writes no files
