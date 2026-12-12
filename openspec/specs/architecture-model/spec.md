# architecture-model Specification

## Purpose

Defines where the architecture model of a solution is declared (attributes in the source plus an optional solution-wide `architecture.json`), when a solution counts as having a model, and how the declarations are checked for consistency.

## Requirements

### Requirement: Model exists when a layer is declared
A solution SHALL have an architecture model when at least one project declares `[assembly: Layer]`. Whether `.architecture/architecture.json` exists SHALL NOT affect this.

#### Scenario: Attributes without json file
- **WHEN** a project declares `[assembly: Layer("Domain", 0)]` and there is no `.architecture/architecture.json`
- **THEN** the model-based tools and `check` run against the model built from the attributes

#### Scenario: No layer declared
- **WHEN** no project declares `[assembly: Layer]`
- **THEN** model-based tools refuse with a message to call `init_metadata`, and the CLI exits with code 2

#### Scenario: Json file without layers
- **WHEN** `.architecture/architecture.json` exists but no project declares `[assembly: Layer]`
- **THEN** the solution has no model (same as "No layer declared")

### Requirement: Forbidden namespaces are declared on the layer
A layer SHALL declare the namespace globs its code must not use in the `ForbiddenNamespaces` argument of `[assembly: Layer]`. `FrameworkInInnerLayer` and `UseCaseLeaksFrameworkType` SHALL use these lists.

#### Scenario: Forbidden namespace used
- **WHEN** a project declares `[assembly: Layer("Domain", 0, ForbiddenNamespaces = new[] { "Microsoft.EntityFrameworkCore*" })]` and a type in it uses `Microsoft.EntityFrameworkCore.DbContext`
- **THEN** `check_architecture` reports `FrameworkInInnerLayer` for that type

#### Scenario: Layer without forbidden namespaces
- **WHEN** a layer declares no `ForbiddenNamespaces`
- **THEN** no namespace is forbidden for that layer

### Requirement: Layer declarations agree across projects
Every project that declares the same layer name SHALL declare the same ring, the same `DisabledRules` and the same `ForbiddenNamespaces` (order ignored). A mismatch SHALL be reported as `ModelUnknownReference` drift at the attribute site.

#### Scenario: Different forbidden namespaces in one layer
- **WHEN** two projects declare layer `Domain`, one with `ForbiddenNamespaces = new[] { "A*" }` and one with `new[] { "B*" }`
- **THEN** `validate_model` reports `ModelUnknownReference` at the second declaration, naming the first

### Requirement: Context relations are declared as attributes
A relation between bounded contexts SHALL be declared with `[assembly: ContextRelation(from, to, pattern, Via = typeof(T))]`, where `from` is the using (downstream) context, `pattern` is a `ContextPattern` and `Via` optionally names the translation type. The materialized context `from` SHALL list the relation.

#### Scenario: Relation materialized
- **WHEN** a project declares `[assembly: ContextRelation("Ordering", "Billing", ContextPattern.CustomerSupplier)]` and both contexts are declared
- **THEN** `get_metadata("Ordering")` lists a relation to `Billing` with pattern `CustomerSupplier`

#### Scenario: Relation names an undeclared context
- **WHEN** a `ContextRelation` names a context that no `[assembly: BoundedContext]` declares
- **THEN** `validate_model` reports `ModelUnknownReference` at the attribute site

#### Scenario: Via type does not exist
- **WHEN** the `Via` typeof does not resolve to a type in the solution
- **THEN** `validate_model` reports `ModelUnknownReference` at the attribute site

### Requirement: architecture.json is optional and holds only global disabled rules
`.architecture/architecture.json` SHALL be optional. When present it SHALL contain only `disabledRules`, the rules turned off for the whole solution (drift rules included). When absent no rule SHALL be disabled globally.

#### Scenario: File absent
- **WHEN** there is no `.architecture/architecture.json`
- **THEN** every rule is reported except those disabled per layer

#### Scenario: Rule disabled globally
- **WHEN** `architecture.json` is `{ "disabledRules": ["AnemicEntity"] }`
- **THEN** no `AnemicEntity` violation is reported anywhere

### Requirement: init_metadata writes only attributes
`init_metadata` SHALL write `[assembly: Layer]` and `[assembly: CompositionRoot]` attributes and SHALL NOT create `architecture.json`. The default `Domain` and `Application` layers SHALL forbid `Microsoft.EntityFrameworkCore*` and `Microsoft.AspNetCore*`. It SHALL change nothing when a project already declares a layer.

#### Scenario: Fresh solution
- **WHEN** `init_metadata` runs on a solution with projects `Shop.Domain` and `Shop.Api` and no layer attributes
- **THEN** `Shop.Domain` gets `[assembly: Layer("Domain", 0, ForbiddenNamespaces = ...)]`, `Shop.Api` gets its layer and `[assembly: CompositionRoot]`, and no `.architecture/architecture.json` is created

#### Scenario: Already initialized
- **WHEN** some project already declares `[assembly: Layer]`
- **THEN** `init_metadata` writes nothing and says the model already exists

### Requirement: set_config replaces the global disabled rules
`set_config` SHALL replace the globally disabled rules and write them to `.architecture/architecture.json`, creating the file if needed. It SHALL accept no other settings.

#### Scenario: Disable a rule globally
- **WHEN** `set_config` is called with `disabledRules: ["AnemicEntity"]` and no file exists
- **THEN** `.architecture/architecture.json` is created containing only that list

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
