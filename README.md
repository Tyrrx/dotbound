# dotnet-architecture-mcp

An MCP server that lets agents analyze, classify and evolve the architecture of a C# solution using Clean Architecture and DDD rules. Roslyn extracts the facts, the agent makes the judgments, and the judgments are stored as JSON in `.architecture/` next to the solution so they can be committed and reviewed.

## Run

```
dotnet run --project Mcp                              # MCP server on stdio
claude mcp add dotnet-arch -- dotnet run --project <repo>/Mcp
dotnet run --project Mcp -- check <solution> [--fail-on info|warning|error] [--include-baselined]   # CI
dotnet run --project Mcp -- validate <solution>       # model still matches the code? (hooks)
dotnet test --project Tests                           # xunit v3 on Microsoft Testing Platform
```
Nix (x86_64/aarch64 Linux; the package bundles the .NET SDK, which MSBuild needs at runtime):
```
nix run <repo> -- check <solution>                    # or: nix build → ./result/bin/dotnet-architecture-mcp
claude mcp add dotnet-arch -- nix run <repo>
nix build .#default.fetch-deps && ./result deps.json  # regenerate deps.json after changing NuGet packages
```
Exit codes: 0 clean, 1 a non-baselined violation reaches `--fail-on` (default `error`), 2 no `.architecture/architecture.json`, 3 model out of sync.

## Model consistency
The model in `.architecture/` must always describe the code. Every tool re-reads changed files (edits are patched in, added/removed files and project changes reload the solution). Drift is:

- META001: the model names a type or project that no longer exists (moved, renamed, deleted)
- META002: a public Domain-layer type is not in the model (once contexts exist)
- META003: a project matches no layer

While there is drift, `check_architecture`, `get_dependency_graph`, `simulate_change`, `record_decision` and `baseline_violations` refuse with `MODEL OUT OF SYNC` and list, per item, the tool that repairs it. `validate_model` gives the full list with rename/move candidates and classification suggestions; `rename_symbols`, `set_classification`, `upsert_context` and `set_config` repair it and report what is left. Agents never edit the JSON by hand.

To validate even when the agent does not call the server, add a Claude Code Stop hook (`.claude/settings.json`). Claude Code blocks only on exit code 2 and feeds stderr back to the agent, hence the mapping. Call the built DLL rather than `dotnet run`, which re-checks the build on every call:
```json
{ "hooks": { "Stop": [ { "hooks": [ { "type": "command",
  "command": "dotnet <repo>/Mcp/bin/Release/net11.0/Mcp.dll validate MySolution.slnx >&2 || exit 2" } ] } ] } }
```

## Files committed next to the solution
```
.architecture/
  architecture.json      layers (ring 0 = innermost), composition root, forbidden namespaces per layer, disabled rules
  contexts/<Name>.json   bounded context: subdomain, aggregates, classified types, glossary, context-map relations
  decisions/NNNN-*.json  architecture decision records
  baseline.json          accepted violations, so CI only fails on new ones
```
Schemas: resource `arch://schema`. Rule catalogue: resource `arch://rules`.

This repo models itself the same way: `Core` (rules and model, no packages) ← `Infrastructure` (Roslyn, JSON store) ← `Mcp` (composition root). See `.architecture/` and check it with `dotnet run --project Mcp -- check dotnet-architecture-mcp.slnx`.

## Tools
| Tool | Purpose |
|---|---|
| `load_solution` | Open a .sln/.slnx with Roslyn (check `loadDiagnostics`); later calls follow file changes |
| `validate_model` | Drift between model and code, with concrete fixes |
| `rename_symbols` | Rewrite type names in the model after a code move or rename |
| `get_dependency_graph` | Project or namespace graph with Ca/Ce/instability/abstractness/distance and cycles |
| `describe_types` | Per-type facts, paged |
| `suggest_classification` | Heuristic role guesses with confidence; writes nothing |
| `init_metadata`, `get_metadata`, `set_config` | Create, read and change `architecture.json`; `layers[].disabledRules` exempts one layer from a rule (the scaffolded `Tests` layer skips CA006) |
| `upsert_context`, `set_classification` | Write bounded contexts (patch: entries merged by key, omitted fields kept) and type roles (symbols are validated) |
| `check_architecture` | Run the rules; returns violation counts per rule and file plus heuristic 0-10 scores (`details: true` with `ruleIds` lists the violations) |
| `simulate_change` | What-if on metadata only: violations introduced and resolved |
| `record_decision`, `baseline_violations` | ADRs and baseline |

Prompts `review`, `classify` and `evolve` carry the workflows.

## Rules
CA001 dependency rule, CA002 frameworks in inner layers, CA003 cycles, CA004 stable dependencies, CA005 DTOs across use-case boundaries, CA006 composition root, DDD001-DDD008 (aggregates, anemic model, value objects, events, repositories, language, context mapping), META001-META003 model drift.

The scores are heuristic: one point per satisfied quick-diagnostic row of the `clean-architecture` and `domain-driven-design` skills, mapped to 0-10.

## Limits
- `simulate_change` works on the model only; for code changes, edit the code and call `validate_model`.
- Multi-targeted projects are analyzed for their first target framework only.
- Type names in metadata are fully qualified without generic arguments.
