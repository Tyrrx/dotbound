# Spec Delta

## ADDED Requirements

### Requirement: Attributes are recognised in namespace Dotbound
The tool SHALL read architecture attributes only from the top-level namespace `Dotbound`, as provided by the `Dotbound.Attributes` library. Annotation files the tool writes SHALL import `Dotbound`. An attribute with the same name in another namespace SHALL NOT be part of the model.

#### Scenario: Attribute from the library
- **GIVEN** a project with `using Dotbound;` and `[assembly: Layer("Domain", 0)]`
- **WHEN** the model is read
- **THEN** the project belongs to layer `Domain`

#### Scenario: Old namespace is not recognised
- **GIVEN** a project that declares its own `Architecture.LayerAttribute` and applies `[assembly: Layer("Domain", 0)]` from it
- **WHEN** the model is read
- **THEN** the project declares no layer

#### Scenario: Written annotations
- **WHEN** the tool writes a classification or a layer into a source file
- **THEN** that file contains `using Dotbound;`
- **AND** no `using Architecture;` is added

#### Scenario: Attributes project excluded from analysis
- **GIVEN** a solution that contains the `Dotbound.Attributes` project, as this repository does
- **WHEN** the solution is analysed
- **THEN** `Dotbound.Attributes` appears in no dependency graph or layer check
