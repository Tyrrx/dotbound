# Dotbound

An MCP server that lets agents analyze, classify and evolve the architecture of a C# solution using Clean Architecture and DDD rules. Roslyn extracts the facts, the agent makes the judgments, and the judgments are stored as attributes in the code (plus decision records in `.architecture/`) so they can be committed and reviewed.

## Install

As a .NET tool (needs the .NET SDK 11 or newer, which MSBuild uses at runtime):
```
dotnet new tool-manifest                              # once per repository
dotnet tool install Dotbound                          # pins the version in the manifest
dotnet tool run dotbound check <solution>
claude mcp add dotbound -- dotnet tool run dotbound
```
The attributes the model is written in (see [Where the model lives](#where-the-model-lives)) are a separate package; add it to each project you annotate:
```
dotnet add package Dotbound.Attributes
```
With Nix, the flake's package (`bin/dotbound`) is the same tool; use it as a flake input or with `nix run` (see below).

## Run

```
dotnet run --project src/Mcp                          # MCP server on stdio
claude mcp add dotbound -- dotnet run --project <repo>/src/Mcp
dotnet run --project src/Mcp -- check <solution> [--fail-on info|warning|error] [--include-baselined]   # CI
dotnet run --project src/Mcp -- validate <solution>   # model still matches the code? (hooks)
dotnet run --project src/Mcp -- install-build-check <solution>   # every solution build validates the model
dotnet test --project test/Tests                      # xunit v3 on Microsoft Testing Platform
```
Nix (x86_64/aarch64 Linux; the package bundles the .NET SDK, which MSBuild needs at runtime):
```
nix run <repo> -- check <solution>                    # or: nix build → ./result/bin/dotbound
claude mcp add dotbound -- nix run <repo>
nix build .#default.fetch-deps && ./result deps.json  # regenerate deps.json after changing NuGet packages
```
Exit codes: 0 clean, 1 a non-baselined violation reaches `--fail-on` (default `error`), 2 no model (no project declares `[assembly: Layer]`), 3 model out of sync. `check` and `validate` take `--format msbuild` to print one canonical MSBuild diagnostic per item (`<file>(<line>): error ARCH-<Rule>: ...`) instead of text.

## Model consistency
The model must always describe the code. Every tool re-reads changed files (edits are patched in, added/removed files and project changes reload the solution). Because the attributes reference types with `typeof`, a rename or move in the IDE updates the model with the code. Drift is:

- `ModelUnknownReference`: an attribute names a context, type or project that does not exist (e.g. `typeof` of a deleted type, an undeclared context name), or a type's context cannot be inferred
- `ModelUnclassifiedType`: a public Domain-layer type has no role attribute (once contexts exist)
- `ModelUnlayeredProject`: a project matches no layer

While there is drift, `check_architecture`, `get_dependency_graph`, `simulate_change`, `record_decision` and `baseline_violations` refuse with `MODEL OUT OF SYNC` and list, per item, how to repair it: the attribute to edit (`file:line`) or `set_classification`. `validate_model` gives the full list with classification suggestions. Agents never edit `.architecture/` by hand.

To validate even when the agent does not call the server, add a Claude Code Stop hook (`.claude/settings.json`). Claude Code blocks only on exit code 2 and feeds stderr back to the agent, hence the mapping. Call the built DLL rather than `dotnet run`, which re-checks the build on every call:
```json
{ "hooks": { "Stop": [ { "hooks": [ { "type": "command",
  "command": "dotnet <repo>/src/Mcp/bin/Release/net11.0/Mcp.dll validate MySolution.slnx >&2 || exit 2" } ] } ] } }
```

### Enforce in the build
Every agent runs `dotnet build`, so the build is the one check no agent can skip:
```
dotbound install-build-check MySolution.slnx
```
This writes `.architecture/ArchValidate.targets` (owned by the tool; run the command again to upgrade it) and one guarded `<Import>` into `Directory.Solution.targets` next to the solution. It creates that file if needed, keeping a `Directory.Solution.targets` from a parent directory in effect. From then on:

- `dotnet build X.slnx`, `--no-incremental` rebuilds and `dotnet test` (Microsoft Testing Platform mode) run `validate` once; drift fails the build with one `ARCH-<Rule>` error per item, at the file and line to fix. Single-project builds skip the check.
- No model (no project declares `[assembly: Layer]`): the check is skipped.
- `-p:ArchValidate=false` turns it off for one build.

The build finds the tool like this: if a local tool manifest (`.config/dotnet-tools.json`) lists `dotbound`, that pinned version runs (`dotnet tool run`; no fallback, so run `dotnet tool restore` after cloning). Otherwise `dotbound` from PATH runs, for example from this flake. If neither works, the build fails and says how to install it.

Building a solution with the check inside a Nix derivation: the sandbox has no restored tools and no network. Either pass `dotnetFlags = [ "-p:ArchValidate=false" ];`, or add this flake's package to `nativeBuildInputs` so the tool is on PATH.

## Where the model lives
What belongs to a type or project is an attribute in the code, from the `Dotbound.Attributes` class library (namespace `Dotbound`, netstandard2.0, no dependencies). The attributes are `[Conditional]`, so they are not compiled into your assemblies. The tool reads them from source with Roslyn.
```csharp
[assembly: BoundedContext("Ordering", Subdomain.Core, Vision = "...", Namespaces = new[] { "Shop.Domain.Ordering*" })]

[AggregateRoot(Members = new[] { typeof(OrderLine) }, Invariants = new[] { "..." }, Events = new[] { typeof(OrderPlaced) }, Repository = typeof(IOrders))]
[GlossaryTerm("Order", "A customer's request to buy goods.")]
public class Order { ... }

[ValueObject] public record Money(decimal Amount, string Currency);   // context inferred from the namespace
[UseCase("Ordering")] public class PlaceOrderHandler { ... }          // outside the context's namespaces: name it
[AcceptViolation(Rule.AnemicEntity, Justification = "...")] public class Legacy { ... }   // accepted debt, replaces a baseline file

[assembly: Layer("Domain", 0, ForbiddenNamespaces = new[] { "Microsoft.EntityFrameworkCore*" })]   // ring 0 = innermost; same on every project of the layer
[assembly: CompositionRoot]
[assembly: ContextRelation("Ordering", "Billing", ContextPattern.AntiCorruptionLayer, Via = typeof(BillingTranslator))]
```
A role's context is, in order: the one it names, the context whose `Namespaces` match the type's namespace, or the only context declared in the same project. `[AcceptViolation]` on the assembly (with `Target` for a namespace or `A -> B` edge) covers project-level violations; `baseline_violations` writes them to `ArchitectureAnnotations.cs`.

Only what has no place in the code is JSON next to the solution, and both are optional:
```
.architecture/
  architecture.json      { "disabledRules": [...] }: rules turned off for the whole solution (set_config)
  decisions/NNNN-*.json  architecture decision records
```
Schemas: resource `arch://schema`. Rule catalogue: resource `arch://rules`.

This repo models itself the same way: `Core` (rules and model, no packages) ← `Application` (use cases and ports) ← `Infrastructure` (Roslyn reader and writer, JSON store) and `Mcp` (MCP and CLI adapters, composition root). See the `ArchitectureAnnotations.cs` files and check it with `dotnet run --project src/Mcp -- check dotbound.slnx`.

## Tools
| Tool | Purpose |
|---|---|
| `load_solution` | Open a .sln/.slnx with Roslyn (check `loadDiagnostics`); later calls follow file changes |
| `validate_model` | Drift between model and code, with concrete fixes |
| `get_dependency_graph` | Project or namespace graph with Ca/Ce/instability/abstractness/distance and cycles |
| `describe_types` | Per-type facts, paged |
| `suggest_classification` | Heuristic role guesses with confidence; writes nothing |
| `init_metadata`, `get_metadata`, `set_config` | Write the default `[assembly: Layer]` attributes, read the model as materialized from the attributes, and change the globally disabled rules (`architecture.json`). `DisabledRules` on a layer exempts that layer from a rule (the scaffolded `Tests` layer skips `NewOutsideCompositionRoot`) |
| `set_classification` | Bulk-write role attributes (`[ValueObject]`, `[UseCase("Ordering")]`, ...) onto type declarations; contexts and aggregates are edited in the code |
| `check_architecture` | Run the rules; returns violation counts per rule and file plus heuristic 0-10 scores (`details: true` with `ruleIds` lists the violations) |
| `simulate_change` | What-if on metadata only: violations introduced and resolved |
| `record_decision`, `baseline_violations` | ADRs; accept current violations by writing `[AcceptViolation]` and remove the accepts that no longer match one |

Prompts `review`, `classify` and `evolve` carry the workflows.

## Rules
Rule ids are the members of the `Architecture.Rule` enum; `arch://rules` describes each one.

- Clean Architecture: `DependencyPointsOutward`, `FrameworkInInnerLayer`, `DependencyCycle`, `UnstableDependency`, `UseCaseLeaksFrameworkType`, `NewOutsideCompositionRoot`
- DDD: `AggregateHeldByReference`, `AnemicEntity`, `ValueObjectWithoutValueSemantics`, `DomainEventNotAFact`, `RepositoryForNonRoot`, `RepositoryMisplaced`, `TechnicalNameInDomain`, `UndeclaredContextDependency`
- Model drift: `ModelUnknownReference`, `ModelUnclassifiedType`, `ModelUnlayeredProject`
- `StaleAccept`: an `[AcceptViolation]` that no longer hides anything (warning; `baseline_violations` removes such accepts)

The scores are heuristic: one point per satisfied quick-diagnostic row of the `clean-architecture` and `domain-driven-design` skills, mapped to 0-10.

## Limits
- `simulate_change` works on the model only; for code changes, edit the code and call `validate_model`.
- Multi-targeted projects are analyzed for their first target framework only.
- Type names in metadata are fully qualified without generic arguments.

## Release
The version is written in one place: `version` in `flake.nix`. To release, bump it and merge to `main`. The `nuget` workflow then builds the package with Nix, pushes it to nuget.org and creates the tag `v<version>` and a GitHub Release with generated notes and the `.nupkg` attached (versions containing `-` become prereleases). Merging without a bump releases nothing.

The workflow needs the repository secret `NUGET_API_KEY`: a nuget.org API key with only the *Push new packages and package versions* scope, limited to the package `Dotbound`. It is used only by the release job, which runs only on pushes to `main`.
```
nix build .#nupkg                                     # ./result/Dotbound.<version>.nupkg
```
Plain `dotnet pack` does not produce the tool package: `PackAsTool` is set only by the flake, so the default build keeps its apphost.
