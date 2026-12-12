# Tasks

## 1. Forbidden namespaces on the layer

- [ ] 1.1 Add `ForbiddenNamespaces` to `LayerAttribute`, `LayerDecl` and `Core.Layer`; read it in `FactExtractor`; verify with a Rules test that `FrameworkInInnerLayer` fires for a namespace forbidden on the layer attribute
- [ ] 1.2 Switch `FrameworkInInnerLayer` and `UseCaseLeaksFrameworkType` to `layer.ForbiddenNamespaces`; drop the forbiddenNamespaces `BadJson` check; verify existing Rules tests pass after the fixtures move (1.4)
- [ ] 1.3 Extend the layer-agreement check in `Metadata.Materialize` to the forbidden list (set comparison); verify with a test that two `Domain` projects with different lists produce `ModelUnknownReference` at the second site
- [ ] 1.4 Move the fixtures' (`Clean`, `Dd`, `Shop`) and this repo's forbidden namespaces onto their `Domain`/`Application` `[assembly: Layer]` attributes; verify `dotnet test` passes
- [ ] 1.5 Add the default globs to `Metadata.DefaultLayers` (Domain, Application) and render them in `AnnotationWriter.DeclareLayers`; verify with an `init_metadata` test that the written `ArchitectureAnnotations.cs` contains `ForbiddenNamespaces = new[] { ... }`

## 2. Context relations as attributes

- [ ] 2.1 Add a `ContextPattern` enum to `Architecture.Attributes` (Core keeps its own, mapped by name like `Subdomain`) and `ContextRelationAttribute(from, to, pattern)` with `Via` as `Type?`; verify `dotnet build`
- [ ] 2.2 Read the attribute in `FactExtractor` into `RelationDecl` on `Annotations` (unresolvable `Via` becomes an `AnnotationError`); verify with an extractor/fixture test
- [ ] 2.3 Materialize relations into `BoundedContext.Relations` grouped by `from`, reporting undeclared context names at the attribute site; remove `ArchitectureConfig.ContextMap` and the remaining `BadJson` helper; verify tests for "relation materialized" and "undeclared context" scenarios

## 3. Optional architecture.json

- [ ] 3.1 Shrink `ArchitectureConfig` to `DisabledRules` with `ArchitectureConfig.None`; `JsonModelStore.LoadConfig` returns `None` for a missing file; remove `IModelStore.Init` and the `schemaVersion` check in `SaveConfig`; verify `dotnet build`
- [ ] 3.2 Make `LoadModel` return null only when no `[assembly: Layer]` is declared; update `LoadSolution.HasModel`; verify a test where a fixture without `architecture.json` runs `check_architecture`
- [ ] 3.3 `InitMetadata` writes only attributes and refuses when a layer is already declared; verify with tests for a fresh solution (no json created) and an initialized one (nothing written)
- [ ] 3.4 Delete this repo's and the fixtures' `architecture.json` files (none disable rules globally); verify `dotnet test` and `dotnet run --project Mcp -- check dotnet-architecture-mcp.slnx` exit 0

## 4. MCP surface, CLI and docs

- [ ] 4.1 Update the descriptions of `init_metadata`, `get_metadata`, `set_config`, `validate_model` and `simulate_change`, the `arch://schema` resource and the server instructions; verify the `Tools.Tests` schema/description assertions
- [ ] 4.2 Change the CLI exit-2 message to "no [assembly: Layer] declared; run init_metadata"; verify with a CLI test or a manual run against a solution without layers
- [ ] 4.3 Update README (exit codes, `.architecture/` listing, tool table) and the header comment in `Attributes.cs`; verify by reading the diff for any remaining mention of forbiddenNamespaces/contextMap in json
- [ ] 4.4 Update SPEC.md §3 and every `architecture.json` reference in it (SPEC.md is currently untracked in the main checkout, not in this worktree); verify `grep -n "forbiddenNamespaces\|contextMap" SPEC.md` only finds attribute usages

## Workflow follow-up

- Archive the change after review.
