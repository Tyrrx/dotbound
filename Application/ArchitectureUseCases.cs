using Core;
using Index = Core.Index;

namespace Application;

public sealed record LoadResult(string Solution, string[] Projects, bool HasMetadata, string[] LoadDiagnostics);
public sealed record Node(string Name, int Ca, int Ce, double Instability, double? Abstractness, double? Distance);
public sealed record Edge(string From, string To);
public sealed record GraphResult(string Level, Node[] Nodes, Edge[] Edges, List<List<string>> Cycles);
public sealed record TypeView(string Fqn, string Kind, string Project, string? Layer, string[] Bases, int MutableMembers, int BehaviourMethods,
    bool HasId, string[] DependsOn, string? Context, ElementKind? Classification, string File, int Line);
public sealed record DescribeResult(int Total, int Page, int PageSize, TypeView[] Items);
public sealed record MetadataBundle(ArchitectureConfig Config, Layer[] Layers, string[] CompositionRoots, BoundedContext[] Contexts, Adr[] Decisions, int Accepted);
public sealed record LayersView(ArchitectureConfig Config, Layer[] Layers, string[] CompositionRoots);
public sealed record SimulatePatch(ArchitectureConfig? Config, ContextPatch[]? Contexts, ClassificationEntry[]? Classify, Layer[]? Layers = null);
public sealed record SimulateResult(Violation[] Introduced, Violation[] Resolved, Scores Before, Scores After);

/// <summary>Everything the MCP tools and the CLI do, independent of how they are called.</summary>
public sealed class ArchitectureUseCases(IFactSource facts, IModelStore store, IAnnotationWriter writer)
{
    static T Guard<T>(Func<T> f)
    {
        try { return f(); }
        catch (ArgumentException e) { throw new UseCaseException(e.Message); }
    }

    static Model Empty => new(ArchitectureConfig.None, [], [], []);

    /// <summary>A solution has a model once some project declares [assembly: Layer]; architecture.json is optional.</summary>
    static bool HasModel(Facts f) => f.Annotations.Layers.Length > 0;

    public Model? LoadModel(Facts f) => HasModel(f) ? Metadata.Materialize(f, store.LoadConfig(f.Root)) : null;

    Model RequireModel(Facts f) => LoadModel(f) ?? throw new UseCaseException("No architecture model yet; call init_metadata first.");

    /// <summary>The gate: current facts and model, or an error telling the agent to repair the model first.</summary>
    async Task<(Facts, Model)> InSyncAsync(CancellationToken ct)
    {
        var f = await facts.CurrentAsync(ct);
        var m = RequireModel(f);
        var result = Validate.Run(f, m);
        if (!result.InSync) throw new UseCaseException(result.Instructions);
        return (f, m);
    }

    static void RequireResolved(Facts f, IEnumerable<BoundedContext> contexts)
    {
        var bad = Metadata.Unresolved(f, contexts);
        if (bad.Length > 0) throw new UseCaseException("These symbols do not resolve to source types (use fully qualified names without generics): " + string.Join("; ", bad));
    }

    /// <summary>Appended to every write so the agent knows whether the repair is complete. Re-reads the code, since writes may edit it.</summary>
    async Task<string> SyncStatus(CancellationToken ct)
    {
        var f = await facts.CurrentAsync(ct);
        return LoadModel(f) is { } m && Rules.Drift(f, m) is { Count: > 0 } d
            ? $" {d.Count} drift item(s) left; call validate_model."
            : " Model in sync with the code.";
    }

    public async Task<LoadResult> LoadSolution(string path, CancellationToken ct)
    {
        var f = await facts.OpenAsync(path, ct);
        return new(f.SolutionPath, [.. f.Projects.Select(p => p.Name)], HasModel(f), f.Diagnostics);
    }

    /// <summary>The current model, or null when no project declares a layer (CLI exit code 2).</summary>
    public async Task<Model?> CurrentModel(CancellationToken ct) => LoadModel(await facts.CurrentAsync(ct));

    public async Task<ValidationResult> ValidateModel(CancellationToken ct, bool forCli = false)
    {
        var f = await facts.CurrentAsync(ct);
        return Validate.Run(f, RequireModel(f), forCli);
    }

    public async Task<GraphResult> GetDependencyGraph(string level, string? scope, CancellationToken ct)
    {
        var (f, _) = await InSyncAsync(ct);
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

    public async Task<DescribeResult> DescribeTypes(string scope, int page, int pageSize, CancellationToken ct)
    {
        var f = await facts.CurrentAsync(ct);
        var model = LoadModel(f);
        var ix = new Index(f, model ?? Empty);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var deps = f.TypeRefs.GroupBy(r => r.FromType).ToDictionary(g => g.Key, g => g.Select(r => r.ToType).Distinct().Order().ToArray());
        var all = f.Types.Where(t => Metadata.Glob(scope, t.Project) || Metadata.Glob(scope, t.Namespace) || Metadata.Glob(scope, t.Fqn)).OrderBy(t => t.Fqn).ToList();
        var items = all.Skip(Math.Max(0, page) * pageSize).Take(pageSize).Select(t => new TypeView(
            t.Fqn, t.Kind, t.Project, model is null ? null : Metadata.LayerOf(model, t.Project)?.Name, t.Bases, t.MutableMembers, t.BehaviourMethods,
            t.HasId, deps.GetValueOrDefault(t.Fqn) ?? [], ix.ContextOf(t.Fqn),
            ix.Classified.TryGetValue(t.Fqn, out var c) ? c.Kind : null, t.File, t.Line)).ToArray();
        return new(all.Count, page, pageSize, items);
    }

    public async Task<Suggestion[]> SuggestClassification(string? scope, bool includeClassified, CancellationToken ct)
    {
        var f = await facts.CurrentAsync(ct);
        return Suggest.For(f, LoadModel(f) ?? Empty, scope, includeClassified);
    }

    public async Task<string> InitMetadata(CancellationToken ct)
    {
        var f = await facts.CurrentAsync(ct);
        if (HasModel(f)) return "The model already exists (a project declares [assembly: Layer]); not changed.";
        var presentation = Metadata.DefaultLayers.Single(l => l.Name == "Presentation");
        writer.DeclareLayers(f, Metadata.DefaultLayers, f.Projects.Select(p => p.Name).FirstOrDefault(p => presentation.Projects.Any(g => Metadata.Glob(g, p))));
        return "Created [assembly: Layer] attributes for the projects whose names match a default layer. "
               + "Review them, add the ones still missing and check [assembly: CompositionRoot]." + await SyncStatus(ct);
    }

    public async Task<object> GetMetadata(string? section, CancellationToken ct)
    {
        var f = await facts.CurrentAsync(ct);
        var model = RequireModel(f);
        return section switch
        {
            null => new MetadataBundle(model.Config, model.Layers, model.CompositionRoots, model.Contexts, store.LoadDecisions(f.Root), f.Annotations.Accepted.Length),
            "layers" => new LayersView(model.Config, model.Layers, model.CompositionRoots),
            "decisions" => store.LoadDecisions(f.Root),
            _ => model.Contexts.FirstOrDefault(c => c.Name == section) ?? throw new UseCaseException($"No context '{section}'."),
        };
    }

    public async Task<string> SetConfig(ArchitectureConfig config, CancellationToken ct)
    {
        var f = await facts.CurrentAsync(ct);
        Guard(() => { store.SaveConfig(f.Root, config); return 0; });
        return $"Wrote {store.ConfigPath(f.Root)}." + await SyncStatus(ct);
    }

    public async Task<string> SetClassification(ClassificationEntry[] entries, CancellationToken ct)
    {
        var f = await facts.CurrentAsync(ct);
        var model = RequireModel(f);
        var missing = entries.Select(e => e.Symbol).Where(s => f.Types.All(t => t.Fqn != s)).ToArray();
        if (missing.Length > 0) throw new UseCaseException("Unknown types: " + string.Join(", ", missing));
        Guard(() => Metadata.ApplyClassification(model.Contexts, entries));   // validates contexts and aggregate ownership
        writer.SetRoles(f, entries);
        return $"Classified {entries.Length} type(s)." + await SyncStatus(ct);
    }

    public async Task<CheckResult> CheckArchitecture(Rule[]? ruleIds, bool includeBaselined, bool details, CancellationToken ct)
    {
        var (f, m) = await InSyncAsync(ct);
        return Checker.Run(f, m, Metadata.Accepted(f), ruleIds, includeBaselined, details);
    }

    public async Task<SimulateResult> SimulateChange(SimulatePatch patch, CancellationToken ct)
    {
        var (f, model) = await InSyncAsync(ct);
        var upserts = Guard(() => (patch.Contexts ?? []).Aggregate(model.Contexts.ToDictionary(c => c.Name),
            (d, p) => { d[p.Name] = Metadata.Merge(d.GetValueOrDefault(p.Name), p); return d; }));
        RequireResolved(f, [.. upserts.Values.Where(c => patch.Contexts?.Any(p => p.Name == c.Name) == true)]);
        var contexts = Guard(() => Metadata.ApplyClassification([.. upserts.Values], patch.Classify ?? []));
        var unknown = (patch.Classify ?? []).Select(e => e.Symbol).Where(x => f.Types.All(t => t.Fqn != x)).ToArray();
        if (unknown.Length > 0) throw new UseCaseException("Unknown types: " + string.Join(", ", unknown));
        var after = model with { Config = patch.Config ?? model.Config, Layers = patch.Layers ?? model.Layers, Contexts = contexts };
        var before = Rules.Check(f, model);
        var next = Rules.Check(f, after);
        var was = before.Select(Metadata.Fingerprint).ToHashSet();
        var now = next.Select(Metadata.Fingerprint).ToHashSet();
        return new([.. next.Where(v => !was.Contains(Metadata.Fingerprint(v)))], [.. before.Where(v => !now.Contains(Metadata.Fingerprint(v)))],
            Rules.Score(f, model, before), Rules.Score(f, after, next));
    }

    public async Task<Adr> RecordDecision(string title, string status, string context, string decision, string consequences, string[]? alternatives, CancellationToken ct)
    {
        if (status is not ("proposed" or "accepted" or "deprecated" or "superseded")) throw new UseCaseException("status must be proposed, accepted, deprecated or superseded.");
        if (string.IsNullOrWhiteSpace(title)) throw new UseCaseException("title is required.");
        var (f, _) = await InSyncAsync(ct);
        return store.SaveDecision(f.Root, title, status, context, decision, consequences, alternatives ?? []);
    }

    /// <summary>Accepts the current violations (all, or of the given rules) and removes the accepts for those rules that hide nothing any more.</summary>
    public async Task<string> BaselineViolations(Rule[]? ruleIds, CancellationToken ct)
    {
        var (f, m) = await InSyncAsync(ct);
        var raw = Rules.Check(f, m, ruleIds);
        var stale = Rules.StaleAccepts(f, raw, ruleIds);
        var accepted = Metadata.Accepted(f);
        var fresh = raw.Where(v => !accepted.Contains(Metadata.AcceptKey(v.RuleId, v.Symbol))).ToList();
        writer.Remove(f, stale);   // first: removal finds attributes by their recorded line
        writer.Accept(f, fresh);
        var total = (await facts.CurrentAsync(ct)).Annotations.Accepted.Length;
        return $"Removed {stale.Length} stale and added {fresh.Select(v => Metadata.AcceptKey(v.RuleId, v.Symbol)).Distinct().Count()} [AcceptViolation]; {total} accepted in total.";
    }
}
