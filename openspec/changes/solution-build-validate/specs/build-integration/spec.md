# Spec Delta

## Purpose

Enforces the architecture model during `dotnet build` of a solution, so that any coding agent or developer who builds the solution cannot miss model drift. Also covers installing that enforcement into a solution through the CLI.

## ADDED Requirements

### Requirement: Solution build validates the model
When the build check is installed, building or rebuilding the solution SHALL run the model validation exactly once per build, after all projects have been built.

#### Scenario: Build of an in-sync solution
- **GIVEN** the build check is installed and the model is in sync with the code
- **WHEN** the user runs `dotnet build X.slnx`
- **THEN** validation runs once
- **AND** the build succeeds

#### Scenario: Rebuild also validates
- **GIVEN** the build check is installed
- **WHEN** the user runs `dotnet build X.slnx --no-incremental`
- **THEN** validation runs once

#### Scenario: Single-project build skips the check
- **GIVEN** the build check is installed
- **WHEN** the user builds one project file instead of the solution
- **THEN** validation does not run

### Requirement: Drift fails the build
The build SHALL fail when validation reports drift, and the build output SHALL contain the drift items and how to repair each one.

#### Scenario: Out-of-sync model
- **GIVEN** the build check is installed and a public Domain type is unclassified
- **WHEN** the user builds the solution
- **THEN** the build fails
- **AND** the output names the type, the rule and the repair step

### Requirement: Solutions without a model are not blocked
When the solution has no `.architecture/architecture.json`, the build check SHALL be skipped without failing the build.

#### Scenario: No architecture.json
- **GIVEN** the build check is installed but `.architecture/architecture.json` does not exist
- **WHEN** the user builds the solution
- **THEN** the build result is the same as without the check
- **AND** a low-importance message says that the check was skipped

### Requirement: The check can be turned off per build
Setting the MSBuild property `ArchValidate` to `false` SHALL disable the build check for that build.

#### Scenario: Opt-out on the command line
- **GIVEN** the build check is installed and the model has drift
- **WHEN** the user runs `dotnet build X.slnx -p:ArchValidate=false`
- **THEN** validation does not run
- **AND** the build succeeds

### Requirement: Missing tool fails with a clear message
When the tool cannot be run because it is not restored or not installed, the build SHALL fail with a message telling the user to run `dotnet tool restore`.

#### Scenario: Tool not restored
- **GIVEN** the tool manifest lists the tool but `dotnet tool restore` has not been run
- **WHEN** the user builds the solution
- **THEN** the build fails
- **AND** the error message contains `dotnet tool restore`

### Requirement: Drift items as MSBuild diagnostics
With `--format msbuild`, the `validate` and `check` commands SHALL print each drift item and each violation as one canonical MSBuild diagnostic. Each diagnostic uses the code `ARCH-<Rule>` and the file and line of the item when they are known. The build check SHALL use this format.

#### Scenario: Drift item with a location
- **GIVEN** a drift item for rule `ModelUnclassifiedType` at `Core/Order.cs` line 12
- **WHEN** `validate X.slnx --format msbuild` runs
- **THEN** it prints a line of the form `Core/Order.cs(12): error ARCH-ModelUnclassifiedType: <problem and repair step>`

#### Scenario: Drift item without a location
- **GIVEN** a drift item that has no source location
- **WHEN** `validate X.slnx --format msbuild` runs
- **THEN** it prints `<solution file>: error ARCH-<Rule>: <message>`

#### Scenario: Exit codes are unchanged
- **WHEN** `validate` or `check` runs with `--format msbuild`
- **THEN** the exit codes are the same as with the default format (0, 1, 2 or 3)

### Requirement: Install command writes a tool-owned targets file
`install-build-check <solution>` SHALL write `.architecture/ArchValidate.targets` next to the solution. If the file already exists, it is overwritten with the current version.

#### Scenario: First install
- **GIVEN** a solution with no build check
- **WHEN** the user runs `install-build-check X.slnx`
- **THEN** `.architecture/ArchValidate.targets` exists next to the solution

#### Scenario: Upgrade by running again
- **GIVEN** `.architecture/ArchValidate.targets` exists from an older tool version
- **WHEN** the user runs `install-build-check X.slnx` with a newer version
- **THEN** the file contains the newer version's content

### Requirement: Install command wires the targets file into the solution build
The install command SHALL make `Directory.Solution.targets` next to the solution import `.architecture/ArchValidate.targets`, guarded by a check that the file exists. It creates the file if it is missing. Otherwise it adds the import while keeping all existing content.

#### Scenario: No Directory.Solution.targets yet
- **GIVEN** no `Directory.Solution.targets` next to the solution or above it
- **WHEN** the install command runs
- **THEN** `Directory.Solution.targets` is created and contains only the import

#### Scenario: Existing Directory.Solution.targets
- **GIVEN** a `Directory.Solution.targets` with user targets next to the solution
- **WHEN** the install command runs
- **THEN** the import is added
- **AND** every existing element and comment is preserved

#### Scenario: Running the command twice
- **GIVEN** the build check is already installed
- **WHEN** the install command runs again
- **THEN** `Directory.Solution.targets` is unchanged, with exactly one import

### Requirement: Install command keeps parent solution targets in effect
When the install command creates `Directory.Solution.targets` and a `Directory.Solution.targets` exists in a parent directory, the new file SHALL also import the parent one, so it does not hide it.

#### Scenario: Parent targets in a monorepo
- **GIVEN** `repo/Directory.Solution.targets` exists and the solution is `repo/src/X.slnx`
- **WHEN** the install command runs
- **THEN** `repo/src/Directory.Solution.targets` imports `repo/Directory.Solution.targets` as well as the architecture targets
- **AND** the targets from the parent still run when the solution builds

### Requirement: Install command reports what it did
The install command SHALL list every file it created or changed. When the local tool manifest does not list the tool, it SHALL print the `dotnet tool install` command needed. It SHALL NOT install the tool or change the manifest itself.

#### Scenario: Tool missing from the manifest
- **GIVEN** no `.config/dotnet-tools.json` lists the tool
- **WHEN** the install command runs
- **THEN** it prints the files it wrote
- **AND** it prints the `dotnet tool install` command for the tool
- **AND** `.config/dotnet-tools.json` is not created or modified
- **AND** it exits with code 0

#### Scenario: Solution not found
- **WHEN** the install command runs with a path that is not an existing `.sln` or `.slnx`
- **THEN** it prints an error
- **AND** it exits with a non-zero code
- **AND** it writes no files
