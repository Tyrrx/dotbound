using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Core;
using Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Index = Core.Index;

namespace Mcp;

public sealed record LoadResult(string Solution, string[] Projects, bool HasMetadata, string[] LoadDiagnostics);
public sealed record Node(string Name, int Ca, int Ce, double Instability, double? Abstractness, double? Distance);
public sealed record Edge(string From, string To);
public sealed record GraphResult(string Level, Node[] Nodes, Edge[] Edges, List<List<string>> Cycles);
public sealed record TypeView(string Fqn, string Kind, string Project, string? Layer, string[] Bases, int MutableMembers, int BehaviourMethods,
    bool HasId, string[] DependsOn, string? Context, ElementKind? Classification, string File, int Line);
public sealed record DescribeResult(int Total, int Page, int PageSize, TypeView[] Items);
public sealed record MetadataBundle(ArchitectureConfig Config, BoundedContext[] Contexts, Adr[] Decisions, int Baselined);
public sealed record SimulatePatch(ArchitectureConfig? Config, ContextPatch[]? Contexts, ClassificationEntry[]? Classify);
public sealed record Rename(string From, string To);
public sealed record SimulateResult(Violation[] Introduced, Violation[] Resolved, Scores Before, Scores After);

[McpServerToolType]
public sealed class ArchTools(SolutionSession session)
{
    static T Guard<T>(Func<T> f)
    {
        try { return f(); }
        catch (ArgumentException e) { throw new McpException(e.Message); }
    }

    /// <summary>
    /// Call-tool filter: the SDK turns unexpected exceptions into a bare "An error occurred."; log them to stderr and
    /// return the message instead. McpException passes through, it already carries the text meant for the agent.
    /// </summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> ReportErrors(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (ctx, ct) =>
        {
            try { return await next(ctx, ct); }
            catch (Exception e) when (e is not McpException and not OperationCanceledException)
            {
                ctx.Services?.GetService<ILogger<ArchTools>>()?.LogError(e, "Tool {Tool} failed", ctx.Params?.Name);
                return new() { IsError = true, Content = [new TextContentBlock { Text = $"{ctx.Params?.Name} failed: {e.GetType().Name}: {e.Message}" }] };
            }
        };

    static void RequireResolved(Facts f, IEnumerable<BoundedContext> contexts)
    {
        var bad = Metadata.Unresolved(f, contexts);
        if (bad.Length > 0) throw new McpException("These symbols do not resolve to source types (use fully qualified names without generics): " + string.Join("; ", bad));
    }

    static void SaveChanged(string root, BoundedContext[] before, BoundedContext[] after)
    {
        string J(BoundedContext c) => JsonSerializer.Serialize(c, ModelStore.Json);
        var old = before.ToDictionary(c => c.Name, J);
        foreach (var c in after.Where(c => !old.TryGetValue(c.Name, out var j) || j != J(c))) ModelStore.SaveContext(root, c);
    }

    /// <summary>Appended to every write so the agent knows whether the repair is complete.</summary>
    static string SyncStatus(Facts f) =>
        ModelStore.LoadModel(f.Root) is { } m && Rules.Drift(f, m) is { Count: > 0 } d
            ? $" {d.Count} drift item(s) left; call validate_model."
            : " Model in sync with the code.";

    static Model Empty => new(new(1, "", null, [], [], []), []);

    [McpServerTool(Name = "load_solution"), Description("Open a .sln/.slnx with Roslyn. Later calls re-read changed files automatically. Check loadDiagnostics: a partial load hides violations.")]
    public async Task<LoadResult> LoadSolution([Description("Path to the .sln or .slnx")] string path, CancellationToken ct)
    {
        var f = await session.OpenAsync(path, ct);
        return new(f.SolutionPath, [.. f.Projects.Select(p => p.Name)], ModelStore.Load(f.Root) is not null, f.Diagnostics);
    }

    [McpServerTool(Name = "validate_model", ReadOnly = true), Description("Compare the persisted architecture model with the current code. Lists drift (META001 missing types, META002 unclassified domain types, META003 projects in no layer) with concrete fixes. Call it after every code change.")]
    public async Task<ValidationResult> ValidateModel(CancellationToken ct)
    {
        var f = await session.CurrentAsync(ct);
        return Validate.Run(f, session.RequireModel(f), session.Previous);
    }

    [McpServerTool(Name = "get_dependency_graph", ReadOnly = true), Description("Dependency graph with Ca/Ce/instability, abstractness and distance (projects only) plus cycles. Refuses while the model is out of sync.")]
    public async Task<GraphResult> GetDependencyGraph([Description("project or namespace")] string level = "project", [Description("Optional glob on node names")] string? scope = null, CancellationToken ct = default)
    {
        var (f, _) = await session.InSyncAsync(ct);
        var g = level == "namespace" ? f.NamespaceGraph() : f.ProjectGraph();
        var ca = g.Keys.ToDictionary(k => k, k => g.Count(kv => kv.Value.Contains(k)));
        var nodes = g.Keys.Where(k => scope is null || Metadata.Glob(scope, k)).Order().Select(k =>
        {
            int ce = g[k].Count, c = ca[k];
            var i = ce + c == 0 ? 0 : (double)ce / (ce + c);
            var p = level == "project" ? f.Projects.FirstOrDefault(x => x.Name == k) : null;
            double? a = p is { Types: > 0 } ? (double)p.AbstractTypes / p.Types : null;
            return new Node(k, c, ce, Math.Round(i, 2), a is null ? null : Math.Round(a.Value, 2), a is null ? null : Math.Round(Math.Abs(a.Value + i - 1), 2));
        }).ToArray();
        var names = nodes.Select(n => n.Name).ToHashSet();
        var edges = g.Where(kv => names.Contains(kv.Key)).SelectMany(kv => kv.Value.Where(names.Contains).Select(t => new Edge(kv.Key, t))).ToArray();
        return new(level, nodes, edges, Facts.Cycles(g));
    }

    [McpServerTool(Name = "describe_types", ReadOnly = true), Description("Structural facts per type: kind, bases, mutability, behaviour count, identity, outgoing dependencies and current classification.")]
    public async Task<DescribeResult> DescribeTypes(
        [Description("Glob matched against project name, namespace or full type name")] string scope = "*",
        int page = 0, [Description("1-200")] int pageSize = 50, CancellationToken ct = default)
    {
        var f = await session.CurrentAsync(ct);
        var model = session.LoadModel(f);
        var ix = new Index(f, model ?? Empty);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var deps = f.TypeRefs.GroupBy(r => r.FromType).ToDictionary(g => g.Key, g => g.Select(r => r.ToType).Distinct().Order().ToArray());
        var all = f.Types.Where(t => Metadata.Glob(scope, t.Project) || Metadata.Glob(scope, t.Namespace) || Metadata.Glob(scope, t.Fqn)).OrderBy(t => t.Fqn).ToList();
        var items = all.Skip(Math.Max(0, page) * pageSize).Take(pageSize).Select(t => new TypeView(
            t.Fqn, t.Kind, t.Project, model is null ? null : Metadata.LayerOf(model.Config, t.Project)?.Name, t.Bases, t.MutableMembers, t.BehaviourMethods,
            t.HasId, deps.GetValueOrDefault(t.Fqn) ?? [], ix.ContextOf(t.Fqn),
            ix.Classified.TryGetValue(t.Fqn, out var c) ? c.Kind : null, t.File, t.Line)).ToArray();
        return new(all.Count, page, pageSize, items);
    }

    [McpServerTool(Name = "suggest_classification", ReadOnly = true), Description("Heuristic guesses of DDD/Clean roles with confidence and reason. Writes nothing; confirm with set_classification.")]
    public async Task<Suggestion[]> SuggestClassification([Description("Glob on project, namespace or type name")] string? scope = null, bool includeClassified = false, CancellationToken ct = default)
    {
        var f = await session.CurrentAsync(ct);
        return Suggest.For(f, session.LoadModel(f) ?? Empty, scope, includeClassified);
    }

    [McpServerTool(Name = "init_metadata"), Description("Scaffold .architecture/architecture.json next to the solution (layers inferred from project names). Never overwrites.")]
    public async Task<string> InitMetadata(CancellationToken ct = default)
    {
        var f = await session.CurrentAsync(ct);
        return ModelStore.Init(f.Root, f.SolutionPath, f.Projects.Select(p => p.Name)) is null
            ? $"{ModelStore.ConfigPath(f.Root)} already exists; not changed."
            : $"Created {ModelStore.ConfigPath(f.Root)}. Review the layer globs and compositionRoot." + SyncStatus(f);
    }

    [McpServerTool(Name = "get_metadata", ReadOnly = true), Description("Read the committed metadata. section: omit for everything, 'layers' for the config, 'decisions' for ADRs, or a bounded context name.")]
    public async Task<object> GetMetadata(string? section = null, CancellationToken ct = default)
    {
        var f = await session.CurrentAsync(ct);
        var model = session.RequireModel(f);
        return section switch
        {
            null => new MetadataBundle(model.Config, model.Contexts, ModelStore.LoadDecisions(f.Root), ModelStore.LoadBaseline(f.Root).Count),
            "layers" => model.Config,
            "decisions" => ModelStore.LoadDecisions(f.Root),
            _ => model.Contexts.FirstOrDefault(c => c.Name == section) ?? throw new McpException($"No context '{section}'."),
        };
    }

    [McpServerTool(Name = "set_config"), Description("Replace architecture.json (layers, composition root, forbidden namespaces per layer, disabled rules globally or per layer via layers[].disabledRules, e.g. CA006 for a Tests layer). Read it with get_metadata('layers') first.")]
    public async Task<string> SetConfig(ArchitectureConfig config, CancellationToken ct = default)
    {
        var f = await session.CurrentAsync(ct);
        Guard(() => { ModelStore.SaveConfig(f.Root, config); return 0; });
        return $"Wrote {ModelStore.ConfigPath(f.Root)}." + SyncStatus(f);
    }

    [McpServerTool(Name = "upsert_context"), Description("Create a bounded context or update one. Scalars you pass replace the stored value. Array entries are added or replaced by key (aggregates by root, elements by symbol, glossary by term, relations by target context, namespaces by value). To delete entries, list their keys in remove. Fields you omit are kept. Every referenced type must be a fully qualified source type.")]
    public async Task<string> UpsertContext(ContextPatch patch, CancellationToken ct = default)
    {
        var f = await session.CurrentAsync(ct);
        var context = Guard(() => Metadata.Merge(ModelStore.LoadContexts(f.Root).FirstOrDefault(c => c.Name == patch.Name), patch));
        RequireResolved(f, [context]);
        Guard(() => { ModelStore.SaveContext(f.Root, context); return 0; });
        return $"Wrote {Metadata.Dir}/contexts/{context.Name}.json." + SyncStatus(f);
    }

    [McpServerTool(Name = "set_classification"), Description("Batch-assign types to a context with a role. Moves a type out of any other context's elements. The contexts must already exist.")]
    public async Task<string> SetClassification(ClassificationEntry[] entries, CancellationToken ct = default)
    {
        var f = await session.CurrentAsync(ct);
        var model = session.RequireModel(f);
        var missing = entries.Select(e => e.Symbol).Where(s => f.Types.All(t => t.Fqn != s)).ToArray();
        if (missing.Length > 0) throw new McpException("Unknown types: " + string.Join(", ", missing));
        var after = Guard(() => Metadata.ApplyClassification(model.Contexts, entries));
        SaveChanged(f.Root, model.Contexts, after);
        return $"Classified {entries.Length} type(s)." + SyncStatus(f);
    }

    [McpServerTool(Name = "rename_symbols"), Description("Rewrite type names everywhere in the model after a code move or rename (aggregates, elements, glossary, relations). Every target must exist in the code.")]
    public async Task<string> RenameSymbols(Rename[] renames, CancellationToken ct = default)
    {
        var f = await session.CurrentAsync(ct);
        var model = session.RequireModel(f);
        var referenced = model.Contexts.SelectMany(Metadata.Symbols).ToHashSet();
        var notInModel = renames.Where(r => !referenced.Contains(r.From)).Select(r => r.From).ToArray();
        if (notInModel.Length > 0) throw new McpException("Not in the model: " + string.Join(", ", notInModel));
        var unknown = renames.Where(r => f.Types.All(t => t.Fqn != r.To)).Select(r => r.To).ToArray();
        if (unknown.Length > 0) throw new McpException("Targets do not exist in the code: " + string.Join(", ", unknown));
        var after = Metadata.RenameSymbols(model.Contexts, renames.ToDictionary(r => r.From, r => r.To));
        SaveChanged(f.Root, model.Contexts, after);
        return $"Renamed {renames.Length} symbol(s)." + SyncStatus(f);
    }

    [McpServerTool(Name = "check_architecture", ReadOnly = true), Description("Run the rule catalogue (see resource arch://rules) against the model; returns violation counts per rule and file plus heuristic 0-10 scores. Drill down with ruleIds and details=true. Refuses while the model is out of sync.")]
    public async Task<CheckResult> CheckArchitecture([Description("Restrict to these rule ids")] string[]? ruleIds = null, bool includeBaselined = false,
        [Description("Also list every violation (message, line, fix hint); combine with ruleIds to keep it small")] bool details = false, CancellationToken ct = default)
    {
        var (f, m) = await session.InSyncAsync(ct);
        return Checker.Run(f, m, ModelStore.LoadBaseline(f.Root), ruleIds, includeBaselined, details);
    }

    [McpServerTool(Name = "simulate_change", ReadOnly = true), Description("What-if on the model: apply a patch (config, context upserts, classifications) in memory and report violations introduced and resolved. For code changes, edit the code and call validate_model then check_architecture.")]
    public async Task<SimulateResult> SimulateChange(SimulatePatch patch, CancellationToken ct = default)
    {
        var (f, model) = await session.InSyncAsync(ct);
        var upserts = Guard(() => (patch.Contexts ?? []).Aggregate(model.Contexts.ToDictionary(c => c.Name),
            (d, p) => { d[p.Name] = Metadata.Merge(d.GetValueOrDefault(p.Name), p); return d; }));
        RequireResolved(f, [.. upserts.Values.Where(c => patch.Contexts?.Any(p => p.Name == c.Name) == true)]);
        var contexts = Guard(() => Metadata.ApplyClassification([.. upserts.Values], patch.Classify ?? []));
        var unknown = (patch.Classify ?? []).Select(e => e.Symbol).Where(x => f.Types.All(t => t.Fqn != x)).ToArray();
        if (unknown.Length > 0) throw new McpException("Unknown types: " + string.Join(", ", unknown));
        var after = new Model(patch.Config ?? model.Config, contexts);
        var before = Rules.Check(f, model);
        var next = Rules.Check(f, after);
        var was = before.Select(Metadata.Fingerprint).ToHashSet();
        var now = next.Select(Metadata.Fingerprint).ToHashSet();
        return new([.. next.Where(v => !was.Contains(Metadata.Fingerprint(v)))], [.. before.Where(v => !now.Contains(Metadata.Fingerprint(v)))],
            Rules.Score(f, model, before), Rules.Score(f, after, next));
    }

    [McpServerTool(Name = "record_decision"), Description("Write an architecture decision record to .architecture/decisions/NNNN-slug.json. Refuses while the model is out of sync.")]
    public async Task<Adr> RecordDecision(string title, [Description("proposed, accepted, deprecated or superseded")] string status,
        string context, string decision, string consequences, string[]? alternatives = null, CancellationToken ct = default)
    {
        if (status is not ("proposed" or "accepted" or "deprecated" or "superseded")) throw new McpException("status must be proposed, accepted, deprecated or superseded.");
        if (string.IsNullOrWhiteSpace(title)) throw new McpException("title is required.");
        var (f, _) = await session.InSyncAsync(ct);
        return ModelStore.SaveDecision(f.Root, title, status, context, decision, consequences, alternatives ?? []);
    }

    [McpServerTool(Name = "baseline_violations"), Description("Accept the current violations (all, or only the given rules) in baseline.json so CI only fails on new ones. Rules not listed keep their entries. Drift cannot be baselined: repair the model instead.")]
    public async Task<string> BaselineViolations(string[]? ruleIds = null, CancellationToken ct = default)
    {
        var (f, m) = await session.InSyncAsync(ct);
        var current = Rules.Check(f, m, ruleIds).Select(Metadata.Fingerprint);
        var kept = ruleIds is null ? [] : ModelStore.LoadBaseline(f.Root).Where(x => !ruleIds.Contains(x.Split('|')[0]));
        var all = kept.Concat(current).ToArray();
        ModelStore.SaveBaseline(f.Root, all);
        return $"Baseline now holds {all.Distinct().Count()} violation(s).";
    }
}

[McpServerResourceType]
public static class ArchResources
{
    [McpServerResource(UriTemplate = "arch://rules", Name = "rules", MimeType = "text/markdown"), Description("The rule catalogue and where each rule comes from.")]
    public static string Rules() =>
        "| Rule | Source | Check |\n|---|---|---|\n" + string.Join("\n", global::Core.Rules.Catalogue.Select(r => $"| {r.Id} | {r.Source} | {r.Check} |"));

    [McpServerResource(UriTemplate = "arch://schema", Name = "schema", MimeType = "application/json"), Description("JSON Schemas of the files under .architecture/.")]
    public static string Schema()
    {
        JsonNode S(Type t) => JsonSchemaExporter.GetJsonSchemaAsNode(ModelStore.Json, t);
        return new JsonObject
        {
            ["architecture.json"] = S(typeof(ArchitectureConfig)),
            ["contexts/<Name>.json"] = S(typeof(BoundedContext)),
            ["decisions/NNNN-slug.json"] = S(typeof(Adr)),
            ["baseline.json"] = S(typeof(Baseline)),
        }.ToJsonString(ModelStore.Json);
    }
}

[McpServerPromptType]
public static class ArchPrompts
{
    [McpServerPrompt(Name = "review"), Description("Assess a solution against Clean Architecture and DDD.")]
    public static string Review([Description("Path to the .sln/.slnx")] string solution) => $"""
         Review the architecture of {solution}.
         1. load_solution; stop and report if loadDiagnostics is non-empty.
         2. If get_metadata fails, run init_metadata, then review layers and compositionRoot with the user and fix them via set_config.
         3. check_architecture for the overview (counts per rule and file), then check_architecture(ruleIds, details: true) for each rule worth explaining.
            Explain each failing row in scores.failedRows in plain language and cite the fixHint.
         4. Propose the three changes with the best payoff. Do not edit code or metadata without confirmation.
         """;

    [McpServerPrompt(Name = "classify"), Description("Classify domain types into bounded contexts and roles.")]
    public static string Classify([Description("Optional glob on project/namespace")] string? scope = null) => $"""
         Classify the types{(scope is null ? "" : $" matching {scope}")}.
         1. suggest_classification and describe_types for the scope.
         2. Propose bounded contexts (name, subdomain core/supporting/generic, namespaces) and ask the user to confirm; the server only suggests roles, you decide.
         3. upsert_context for each context (aggregates with invariants, glossary, relations), then set_classification for the remaining types.
         4. check_architecture for META001/META002 and the DDD rules; fix what is wrong in the metadata.
         """;

    [McpServerPrompt(Name = "evolve"), Description("Fix a violation or change the architecture deliberately.")]
    public static string Evolve([Description("Rule id or goal, e.g. CA001")] string goal) => $"""
         Work towards: {goal}.
         1. check_architecture, then check_architecture(ruleIds, details: true) for the rules involved; pick the violations that matter.
         2. simulate_change for any model change (layers, contexts, relations) and read what it introduces or resolves.
         3. Refactor the code with your refactoring tools.
         4. validate_model. Repair every drift item with rename_symbols, set_classification, upsert_context or set_config until the model is in sync.
         5. check_architecture again: the violation must be gone and no new one introduced.
         6. record_decision for every decision that was not obvious (alternatives included). Use baseline_violations only for debt the user explicitly accepts.
         """;

    public const string Instructions = """
                                       This server keeps an architecture model of a .NET solution in .architecture/ (layers, bounded contexts, classifications, decisions) and checks the code against it.
                                       The model must always describe the code. Every tool re-reads changed files; check_architecture, get_dependency_graph, simulate_change,
                                       record_decision and baseline_violations refuse with MODEL OUT OF SYNC while it does not.
                                       After every code change call validate_model and repair the model with rename_symbols, set_classification, upsert_context or set_config
                                       before doing anything else. Never edit the files under .architecture/ by hand; the tools validate every symbol.
                                       """;
}