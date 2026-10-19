# dotnet-architecture-mcp

An MCP server that lets agents analyze, classify and evolve the architecture of a C# solution using Clean Architecture and DDD rules. Roslyn extracts the facts, the agent makes the judgments, and the judgments are stored as JSON in `.architecture/` next to the solution so they can be committed and reviewed.

## Run

```
dotnet run --project Mcp                              # MCP server on stdio
claude mcp add dotnet-arch -- dotnet run --project <repo>/Mcp
dotnet run --project Mcp -- check <solution> [--fail-on info|warning|error] [--include-baselined]   # CI
dotnet test --project Tests                           # xunit v3 on Microsoft Testing Platform
```
`check` exits 0 when clean, 1 when a non-baselined violation reaches `--fail-on` (default `error`), 2 when `.architecture/architecture.json` is missing.

## Files committed next to the solution
```
.architecture/
  architecture.json      layers (ring 0 = innermost), composition root, forbidden namespaces per layer, disabled rules
  contexts/<Name>.json   bounded context: subdomain, aggregates, classified types, glossary, context-map relations
  decisions/NNNN-*.json  architecture decision records
  baseline.json          accepted violations, so CI only fails on new ones
```
Schemas: resource `arch://schema`. Rule catalogue: resource `arch://rules`.

## Tools
| Tool | Purpose |
|---|---|
| `load_solution` | Open a .sln/.slnx with Roslyn (check `loadDiagnostics`) |
| `get_dependency_graph` | Project or namespace graph with Ca/Ce/instability/abstractness/distance and cycles |
| `describe_types` | Per-type facts, paged |
| `suggest_classification` | Heuristic role guesses with confidence; writes nothing |
| `init_metadata`, `get_metadata`, `set_config` | Create, read and change `architecture.json` |
| `upsert_context`, `set_classification` | Write bounded contexts and type roles (symbols are validated) |
| `check_architecture` | Run the rules; returns violations and heuristic 0-10 scores |
| `simulate_change` | What-if on metadata only: violations introduced and resolved |
| `record_decision`, `baseline_violations` | ADRs and baseline |

Prompts `review`, `classify` and `evolve` carry the workflows.

## Rules
CA001 dependency rule, CA002 frameworks in inner layers, CA003 cycles, CA004 stable dependencies, CA005 DTOs across use-case boundaries, CA006 composition root, DDD001-DDD008 (aggregates, anemic model, value objects, events, repositories, language, context mapping), META001/META002 metadata drift.

The scores are heuristic: one point per satisfied quick-diagnostic row of the `clean-architecture` and `domain-driven-design` skills, mapped to 0-10.

## Limits
- Code moves are not simulated; refactor, then run `check_architecture`.
- Multi-targeted projects are analyzed for their first target framework only.
- Type names in metadata are fully qualified without generic arguments.
