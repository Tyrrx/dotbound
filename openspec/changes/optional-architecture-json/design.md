# Design

## Context

See proposal.md for motivation and specs/architecture-model/spec.md for behavior. Today `ArchitectureUseCases.LoadModel` returns null whenever `IModelStore.LoadConfig` finds no file, and that null is the single "no model" signal used by `RequireModel`, `LoadSolution` (`HasModel`), the CLI (exit 2) and the `Empty` fallbacks in `DescribeTypes`/`SuggestClassification`. `Metadata.Materialize` already builds layers, composition roots and contexts from attributes and reports `BadJson` problems for the json-side `forbiddenNamespaces` and `contextMap`. The `solution` field is written by `Init` and never read.

## Goals / Non-Goals

**Goals:**
- One source per setting: no field can be declared both in json and in attributes.
- Keep the change mostly mechanical: reuse the existing layer-agreement check and attribute-site problem reporting.

**Non-Goals:**
- Moving decision records (`.architecture/decisions/`) anywhere else.
- A solution-wide attribute or MSBuild property for globally disabled rules.
- Compatibility with the old `architecture.json` layout: the only existing models are this repo's and the test fixtures, converted in this change.

## Decisions

**Forbidden namespaces on `LayerAttribute`, not a per-project attribute.** The rules ask "what does this layer forbid", so the list stays a layer property: `Layer` gains `ForbiddenNamespaces`, `LayerDecl` carries it, and `FrameworkInInnerLayer` / `UseCaseLeaksFrameworkType` read `layer.ForbiddenNamespaces` instead of `Config.ForbiddenNamespaces[layer.Name]`. The agreement check in `Materialize` (ring, DisabledRules) extends to the forbidden list, compared as sets. Alternative (`[assembly: ForbiddenNamespace]` per project, union) was rejected: it lets projects of one layer drift apart and needs a new merge rule.

**`ContextRelationAttribute` on the assembly, `ContextPattern` in `Architecture.Attributes`.** `Via` becomes `Type?`, so `FactExtractor` resolves it like other `typeof` arguments and an unresolvable one becomes an `AnnotationError`. `Annotations` gains `RelationDecl(From, To, Pattern, Via, Site)`; `Materialize` groups them by `From` into `BoundedContext.Relations` and reports unknown context names at the attribute site. The `BadJson` helper disappears with the last json-side reference check. Alternative (a `Relations` property on `BoundedContextAttribute`) was rejected: attribute arguments cannot hold arrays of structured values.

**`ArchitectureConfig` shrinks to `DisabledRules`.** `record ArchitectureConfig(Rule[] DisabledRules)` with `ArchitectureConfig.None = new([])`. `IModelStore.LoadConfig` returns `None` for a missing file, so it no longer answers "is there a model". `IModelStore.Init` is removed; `ConfigPath` stays for messages.

**"Has a model" = `f.Annotations.Layers.Length > 0`.** `LoadModel` returns null only in that case, so `RequireModel`, `HasModel`, the CLI exit 2 and the `Empty` fallbacks keep their current shape. `InitMetadata`'s "already exists" guard checks the same condition. Alternative (json exists OR layers declared) was rejected: a json-only solution would be a model without layers, which every rule treats as empty.

**No legacy handling at load.** `JsonModelStore.LoadConfig` deserializes `{ disabledRules }` and System.Text.Json ignores any other property. No one else uses the tool yet, so a guard against old files would protect nothing.

**`set_config` keeps its name.** Its payload is the shrunken `ArchitectureConfig`; the tool description loses the forbidden-namespace and contextMap text. `SimulatePatch.Config` keeps working with the smaller record; forbidden namespaces are simulated through `SimulatePatch.Layers`, which now carry them.

**`DeclareLayers` writes forbidden namespaces.** `Metadata.DefaultLayers` gets the EF Core / ASP.NET Core globs on `Domain` and `Application`, and `AnnotationWriter` renders `ForbiddenNamespaces = new[] { ... }` next to `DisabledRules`.

## Risks / Trade-offs

- [The same forbidden list is repeated in every project of a layer] → `init_metadata` writes it; the agreement check catches divergence.
- [Global `disabledRules` still needs the `.architecture/` folder] → accepted; it is the only setting without a natural attribute home, and it is optional.

## Migration Plan

This repo and the `Clean`, `Dd` and `Shop` fixtures are the only existing models. They are converted in this change: their `forbiddenNamespaces` move onto the `Domain`/`Application` `Layer` attributes (for this repo: `Core` and `Application`) and their `architecture.json` files are deleted, since none disables a rule globally. Rollback is reverting the commit.
