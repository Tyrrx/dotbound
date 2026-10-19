using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using ModelContextProtocol;
using ModelContextProtocol.Server;

/// <summary>Holds the loaded solution facts between tool calls.</summary>
public sealed class SolutionSession
{
    public Facts? Facts { get; set; }
    public Facts Require() => Facts ?? throw new McpException("No solution loaded. Call load_solution first.");
    public Model Model() => Metadata.LoadModel(Require().Root) ?? throw new McpException("No .architecture/architecture.json; call init_metadata first.");
}

public sealed record LoadResult(string Solution, string[] Projects, bool HasMetadata, string[] LoadDiagnostics);
public sealed record Node(string Name, int Ca, int Ce, double Instability, double? Abstractness, double? Distance);
public sealed record Edge(string From, string To);
public sealed record GraphResult(string Level, Node[] Nodes, Edge[] Edges, List<List<string>> Cycles);
public sealed record TypeView(string Fqn, string Kind, string Project, string? Layer, string[] Bases, int MutableMembers, int BehaviourMethods,
    bool HasId, string[] DependsOn, string? Context, ElementKind? Classification, string File, int Line);
public sealed record DescribeResult(int Total, int Page, int PageSize, TypeView[] Items);
public sealed record MetadataBundle(ArchitectureConfig Config, BoundedContext[] Contexts, Adr[] Decisions, int Baselined);
public sealed record SimulatePatch(ArchitectureConfig? Config, BoundedContext[]? Contexts, ClassificationEntry[]? Classify);
public sealed record SimulateResult(Violation[] Introduced, Violation[] Resolved, Scores Before, Scores After);

[McpServerToolType]
public sealed class ArchTools(SolutionSession session)
{
    static T Guard<T>(Func<T> f)
    {
        try { return f(); }
        catch (ArgumentException e) { throw new McpException(e.Message); }
    }

    static void RequireResolved(Facts f, IEnumerable<BoundedContext> contexts)
    {
        var bad = Metadata.Unresolved(f, contexts);
        if (bad.Length > 0) throw new McpException("These symbols do not resolve to source types (use fully qualified names without generics): " + string.Join("; ", bad));
    }

    static void SaveChanged(string root, BoundedContext[] before, BoundedContext[] after)
    {
        string J(BoundedContext c) => JsonSerializer.Serialize(c, Metadata.Json);
        var old = before.ToDictionary(c => c.Name, J);
        foreach (var c in after.Where(c => !old.TryGetValue(c.Name, out var j) || j != J(c))) Metadata.SaveContext(root, c);
    }

    [McpServerTool(Name = "load_solution"), Description("Open a .sln/.slnx with Roslyn and cache the facts for later calls. Check loadDiagnostics: a partial load hides violations.")]
    public async Task<LoadResult> LoadSolution([Description("Path to the .sln or .slnx")] string path, CancellationToken ct)
    {
        var f = session.Facts = await Facts.LoadAsync(path, ct);
        return new(f.SolutionPath, [.. f.Projects.Select(p => p.Name)], Metadata.Load(f.Root) is not null, f.Diagnostics);
    }

    [McpServerTool(Name = "get_dependency_graph", ReadOnly = true), Description("Dependency graph with Ca/Ce/instability, abstractness and distance (projects only) plus cycles.")]
    public GraphResult GetDependencyGraph([Description("project or namespace")] string level = "project", [Description("Optional glob on node names")] string? scope = null)
    {
        var f = session.Require();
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
    public DescribeResult DescribeTypes(
        [Description("Glob matched against project name, namespace or full type name")] string scope = "*",
        int page = 0, [Description("1-200")] int pageSize = 50)
    {
        var f = session.Require();
        var model = Metadata.LoadModel(f.Root);
        var ix = new Index(f, model ?? new Model(new(1, "", null, [], [], []), []));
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
    public Suggestion[] SuggestClassification([Description("Glob on project, namespace or type name")] string? scope = null, bool includeClassified = false)
    {
        var f = session.Require();
        return Suggest.For(f, Metadata.LoadModel(f.Root) ?? new Model(new(1, "", null, [], [], []), []), scope, includeClassified);
    }

    [McpServerTool(Name = "init_metadata"), Description("Scaffold .architecture/architecture.json next to the solution (layers inferred from project names). Never overwrites.")]
    public string InitMetadata()
    {
        var f = session.Require();
        return Metadata.Init(f.Root, f.SolutionPath, f.Projects.Select(p => p.Name)) is null
            ? $"{Metadata.ConfigPath(f.Root)} already exists; not changed."
            : $"Created {Metadata.ConfigPath(f.Root)}. Review the layer globs and compositionRoot.";
    }

    [McpServerTool(Name = "get_metadata", ReadOnly = true), Description("Read the committed metadata. section: omit for everything, 'layers' for the config, 'decisions' for ADRs, or a bounded context name.")]
    public object GetMetadata(string? section = null)
    {
        var f = session.Require();
        var model = session.Model();
        return section switch
        {
            null => new MetadataBundle(model.Config, model.Contexts, Metadata.LoadDecisions(f.Root), Metadata.LoadBaseline(f.Root).Count),
            "layers" => model.Config,
            "decisions" => Metadata.LoadDecisions(f.Root),
            _ => model.Contexts.FirstOrDefault(c => c.Name == section) ?? throw new McpException($"No context '{section}'."),
        };
    }

    [McpServerTool(Name = "set_config"), Description("Replace architecture.json (layers, composition root, forbidden namespaces per layer, disabled rules). Read it with get_metadata('layers') first.")]
    public string SetConfig(ArchitectureConfig config)
    {
        var f = session.Require();
        Guard(() => { Metadata.SaveConfig(f.Root, config); return 0; });
        return $"Wrote {Metadata.ConfigPath(f.Root)}.";
    }

    [McpServerTool(Name = "upsert_context"), Description("Create or replace one bounded context file. Every referenced type must be a fully qualified source type.")]
    public string UpsertContext(BoundedContext context)
    {
        var f = session.Require();
        RequireResolved(f, [context]);
        Guard(() => { Metadata.SaveContext(f.Root, context); return 0; });
        return $"Wrote {Metadata.Dir}/contexts/{context.Name}.json.";
    }

    [McpServerTool(Name = "set_classification"), Description("Batch-assign types to a context with a role. Moves a type out of any other context's elements. The contexts must already exist.")]
    public string SetClassification(ClassificationEntry[] entries)
    {
        var f = session.Require();
        var model = session.Model();
        var missing = entries.Select(e => e.Symbol).Where(s => f.Types.All(t => t.Fqn != s)).ToArray();
        if (missing.Length > 0) throw new McpException("Unknown types: " + string.Join(", ", missing));
        var after = Guard(() => Metadata.ApplyClassification(model.Contexts, entries));
        SaveChanged(f.Root, model.Contexts, after);
        return $"Classified {entries.Length} type(s).";
    }

    [McpServerTool(Name = "check_architecture", ReadOnly = true), Description("Run the rule catalogue (see resource arch://rules) against the metadata; returns violations and heuristic 0-10 scores for Clean Architecture and DDD.")]
    public CheckResult CheckArchitecture([Description("Restrict to these rule ids")] string[]? ruleIds = null, bool includeBaselined = false)
    {
        var f = session.Require();
        return Checker.Run(f, session.Model(), Metadata.LoadBaseline(f.Root), ruleIds, includeBaselined);
    }

    [McpServerTool(Name = "simulate_change", ReadOnly = true), Description("What-if on metadata only: apply a patch (config, context upserts, classifications) in memory and report violations introduced and resolved. Code moves are not simulated; refactor first, then check_architecture.")]
    public SimulateResult SimulateChange(SimulatePatch patch)
    {
        var f = session.Require();
        var model = session.Model();
        var contexts = model.Contexts.Where(c => patch.Contexts?.All(p => p.Name != c.Name) ?? true).Concat(patch.Contexts ?? []).ToArray();
        contexts = Guard(() => Metadata.ApplyClassification(contexts, patch.Classify ?? []));
        // only what the patch introduces must resolve; stale symbols already on disk are META001's job
        RequireResolved(f, patch.Contexts ?? []);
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

    [McpServerTool(Name = "record_decision"), Description("Write an architecture decision record to .architecture/decisions/NNNN-slug.json.")]
    public Adr RecordDecision(string title, [Description("proposed, accepted, deprecated or superseded")] string status,
        string context, string decision, string consequences, string[]? alternatives = null)
    {
        if (status is not ("proposed" or "accepted" or "deprecated" or "superseded")) throw new McpException("status must be proposed, accepted, deprecated or superseded.");
        if (string.IsNullOrWhiteSpace(title)) throw new McpException("title is required.");
        return Metadata.SaveDecision(session.Require().Root, title, status, context, decision, consequences, alternatives ?? []);
    }

    [McpServerTool(Name = "baseline_violations"), Description("Accept the current violations (all, or only the given rules) in baseline.json so CI only fails on new ones. Rules not listed keep their existing baseline entries.")]
    public string BaselineViolations(string[]? ruleIds = null)
    {
        var f = session.Require();
        var current = Rules.Check(f, session.Model(), ruleIds).Select(Metadata.Fingerprint);
        var kept = ruleIds is null ? [] : Metadata.LoadBaseline(f.Root).Where(x => !ruleIds.Contains(x.Split('|')[0]));
        var all = kept.Concat(current).ToArray();
        Metadata.SaveBaseline(f.Root, all);
        return $"Baseline now holds {all.Distinct().Count()} violation(s).";
    }
}

[McpServerResourceType]
public static class ArchResources
{
    [McpServerResource(UriTemplate = "arch://rules", Name = "rules", MimeType = "text/markdown"), Description("The rule catalogue and where each rule comes from.")]
    public static string Rules() =>
        "| Rule | Source | Check |\n|---|---|---|\n" + string.Join("\n", global::Rules.Catalogue.Select(r => $"| {r.Id} | {r.Source} | {r.Check} |"));

    [McpServerResource(UriTemplate = "arch://schema", Name = "schema", MimeType = "application/json"), Description("JSON Schemas of the files under .architecture/.")]
    public static string Schema()
    {
        JsonNode S(Type t) => JsonSchemaExporter.GetJsonSchemaAsNode(Metadata.Json, t);
        return new JsonObject
        {
            ["architecture.json"] = S(typeof(ArchitectureConfig)),
            ["contexts/<Name>.json"] = S(typeof(BoundedContext)),
            ["decisions/NNNN-slug.json"] = S(typeof(Adr)),
            ["baseline.json"] = S(typeof(Baseline)),
        }.ToJsonString(Metadata.Json);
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
        3. check_architecture. Group violations by rule, explain each failing row in scores.failedRows in plain language, and cite the fixHint.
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
        1. check_architecture and pick the violations that matter.
        2. simulate_change for any metadata change (layers, contexts, relations) and read what it introduces or resolves.
        3. Refactor the code with your refactoring tools, then check_architecture again; the violation must be gone and no new one introduced.
        4. record_decision for every decision that was not obvious (alternatives included). Use baseline_violations only for debt the user explicitly accepts.
        """;
}
