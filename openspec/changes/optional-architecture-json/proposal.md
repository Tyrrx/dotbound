# Proposal

## Why

Layers and composition roots already moved into `[assembly: Layer]` / `[assembly: CompositionRoot]`, but `.architecture/architecture.json` is still mandatory: a solution without it has "no model", even when every project declares its layer. Forbidden namespaces and the context map are per-layer / per-context facts that belong next to the code like the rest of the model; only the globally disabled rules have no natural attribute home.

## What Changes

- Forbidden namespaces move onto the layer attribute: `[assembly: Layer("Domain", 0, ForbiddenNamespaces = new[] { "Microsoft.EntityFrameworkCore*" })]`. Every project of a layer must declare the same list (same agreement check as ring and `DisabledRules`).
- The context map moves into a new assembly attribute `[assembly: ContextRelation("Ordering", "Billing", ContextPattern.CustomerSupplier, Via = typeof(BillingTranslator))]`; `ContextPattern` moves into `Architecture.Attributes`.
- `architecture.json` becomes optional and holds only `disabledRules` (global). A missing file means no globally disabled rules.
- `schemaVersion`, `solution`, `forbiddenNamespaces` and `contextMap` are removed from `architecture.json`. The tool has no external users yet, so there is no compatibility handling; this repo's own model is converted in this change.
- "The solution has a model" now means at least one project declares `[assembly: Layer]`; it no longer depends on `architecture.json`. CLI exit code 2 means "no layer declared".
- `init_metadata` writes only attributes (including the default forbidden namespaces on the Domain and Application layers) and never creates `architecture.json`.
- `set_config` only replaces the globally disabled rules; it is the only thing that creates `architecture.json`.
- This repo's own `.architecture/architecture.json` and the test fixtures are migrated to attributes.

## Capabilities

### New Capabilities
- `architecture-model`: how the architecture model of a solution is declared (attributes in the source, optional solution-wide `architecture.json`), when a model exists, and how declarations are checked for consistency.

### Modified Capabilities
<!-- none: no specs exist yet under openspec/specs/ -->

## Impact

- `Architecture.Attributes/Attributes.cs`: `LayerAttribute.ForbiddenNamespaces`, new `ContextRelationAttribute`, `ContextPattern` enum.
- `Core`: `ArchitectureConfig` shrinks to `DisabledRules`; `Layer` gains `ForbiddenNamespaces`; `Annotations` gains relation declarations; `Metadata.Materialize` builds both from attributes; `Rules` read forbidden namespaces from the layer.
- `Infrastructure`: `FactExtractor` reads the new attribute arguments; `AnnotationWriter.DeclareLayers` writes forbidden namespaces; `JsonModelStore` loads an optional file, `Init` goes away.
- `Application`: `IModelStore` loses `Init`/`ConfigPath` for scaffolding; `LoadModel`, `LoadSolution`, `InitMetadata`, `SetConfig`, `SimulateChange` follow the new existence rule.
- `Mcp`: tool descriptions (`init_metadata`, `get_metadata`, `set_config`, `validate_model`), `arch://schema`, CLI exit code 2 message.
- Docs: README, SPEC §3, the header comment in `Attributes.cs`.
- Tests and fixtures (`Clean`, `Dd`, `Shop`), plus this repo's `.architecture/architecture.json`.
