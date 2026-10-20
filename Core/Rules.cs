using System.Text.RegularExpressions;

namespace Core;

public enum Severity { Info, Warning, Error }

/// <param name="Project">The project whose code breaks the rule; decides which layer's disabledRules apply.</param>
public sealed record Violation(Rule RuleId, Severity Severity, string? File, int? Line, string Symbol, string Message, string FixHint, string? Project = null);
public sealed record Scores(int CleanArchitecture, int DomainDrivenDesign, string[] FailedRows);
public sealed record RuleInfo(Rule Id, string Source, string Check);

public static class Naming
{
    static readonly HashSet<string> Irregular = ["Sent", "Paid", "Built", "Left", "Lost", "Won", "Made", "Taken", "Given", "Shown", "Begun", "Chosen", "Done", "Set", "Put", "Cut"];
    static readonly string[] Vague = ["Manager", "Helper", "Processor", "Utils", "Util", "Utility"];

    public static bool IsPastTense(string typeName)
    {
        var words = Regex.Matches(typeName, "[A-Z][a-z0-9]*").Select(m => m.Value).ToList();
        if (words.Count > 1 && words[^1] == "Event") words.RemoveAt(words.Count - 1);
        return words.Count > 0 && (words[^1].EndsWith("ed") || Irregular.Contains(words[^1]));
    }

    public static bool IsVague(string typeName) =>
        Vague.Any(typeName.EndsWith) || Regex.IsMatch(typeName, "^Data([A-Z]|$)");
}

/// <summary>Lookup tables shared by the rules: what each type is, and which context it lives in.</summary>
public sealed class Index
{
    public Dictionary<string, TypeFact> Types { get; }
    public Dictionary<string, (string Context, ElementKind Kind)> Classified { get; } = [];
    public HashSet<string> Roots { get; } = [];
    readonly BoundedContext[] _contexts;

    public Index(Facts f, Model m)
    {
        _contexts = m.Contexts;
        // ponytail: same FQN in two projects keeps the first; key by (project, fqn) if rules ever need both.
        Types = f.Types.DistinctBy(t => t.Fqn, StringComparer.Ordinal).ToDictionary(t => t.Fqn, t => t, StringComparer.Ordinal);
        foreach (var c in m.Contexts)
        {
            foreach (var a in c.Aggregates) { Classified.TryAdd(a.Root, (c.Name, ElementKind.AggregateRoot)); Roots.Add(a.Root); }
            foreach (var e in c.Elements)
            {
                Classified.TryAdd(e.Symbol, (c.Name, e.Kind));
                if (e.Kind == ElementKind.AggregateRoot) Roots.Add(e.Symbol);
            }
        }
        foreach (var c in m.Contexts)
        foreach (var a in c.Aggregates)
        {
            foreach (var x in a.Members) Classified.TryAdd(x, (c.Name, ElementKind.Entity));
            foreach (var x in a.Events) Classified.TryAdd(x, (c.Name, ElementKind.DomainEvent));
            if (a.Repository is { } r) Classified.TryAdd(r, (c.Name, ElementKind.Repository));
        }
    }

    public string? ContextOf(string fqn) =>
        Classified.TryGetValue(fqn, out var c) ? c.Context
            : Types.TryGetValue(fqn, out var t)
                ? _contexts.FirstOrDefault(x => x.Namespaces.Any(g => Metadata.Glob(g, t.Namespace)))?.Name
                : null;

    public IEnumerable<TypeFact> OfKind(ElementKind k) =>
        Classified.Where(kv => kv.Value.Kind == k && Types.ContainsKey(kv.Key)).Select(kv => Types[kv.Key]);
}

public static class Rules
{
    public static readonly RuleInfo[] Catalogue =
    [
        new(Rule.DependencyPointsOutward, "Clean Architecture: Dependency Rule", "A project in an inner layer references a project in an outer layer."),
        new(Rule.FrameworkInInnerLayer, "Clean Architecture: frameworks are details", "Code in a layer uses a namespace configured as forbidden for that layer (default: EF Core, ASP.NET Core in Domain/Application)."),
        new(Rule.DependencyCycle, "Clean Architecture: Acyclic Dependencies Principle", "Cycle in the project graph (error) or namespace graph (warning)."),
        new(Rule.UnstableDependency, "Clean Architecture: Stable Dependencies Principle", "A project depends on a project with higher instability I = Ce/(Ca+Ce)."),
        new(Rule.UseCaseLeaksFrameworkType, "Clean Architecture: data crossing boundaries", "A type classified UseCase exposes a forbidden (framework/persistence) type in its public signature instead of a DTO."),
        new(Rule.NewOutsideCompositionRoot, "Clean Architecture: Main is the plugin", "A type outside the composition root instantiates an Infrastructure-layer type with new."),
        new(Rule.AggregateHeldByReference, "DDD: aggregates", "A type in an aggregate holds an object reference to another aggregate's root (reference by ID instead)."),
        new(Rule.AnemicEntity, "DDD: anemic domain model", "An AggregateRoot/Entity has public setters but no behaviour methods."),
        new(Rule.ValueObjectWithoutValueSemantics, "DDD: value objects", "A ValueObject is mutable, or is a class without record/Equals value equality."),
        new(Rule.DomainEventNotAFact, "DDD: domain events", "A DomainEvent is not named in past tense or is mutable."),
        new(Rule.RepositoryForNonRoot, "DDD: repositories", "A repository exposes an entity that is not an aggregate root."),
        new(Rule.RepositoryMisplaced, "DDD: repositories", "A repository interface lives outside the Domain layer, or its implementation lives inside it."),
        new(Rule.TechnicalNameInDomain, "DDD: ubiquitous language", "A Domain-layer type is named Manager/Helper/Processor/Utils/Data*."),
        new(Rule.UndeclaredContextDependency, "DDD: context mapping", "A type references another bounded context without a declared relation, or bypasses the relation's ACL type."),
        new(Rule.ModelUnknownReference, "Metadata drift", "An attribute or architecture.json names a context, type or project that does not exist, or a type's context cannot be inferred."),
        new(Rule.ModelUnclassifiedType, "Metadata drift", "A public Domain-layer type is not classified in any context (only checked once contexts exist)."),
        new(Rule.ModelUnlayeredProject, "Metadata drift", "A solution project matches no layer."),
        new(Rule.StaleAccept, "Model hygiene", "An [AcceptViolation] matches no current violation: the violation was fixed or the rule is disabled."),
    ];

    public static List<Violation> Check(Facts f, ArchitectureConfig c, Rule[]? only = null) => Check(f, new Model(c, []), only);

    public static List<Violation> Check(Facts f, Model m, Rule[]? only = null)
    {
        var ix = new Index(f, m);
        IEnumerable<Violation> all =
        [
            .. DependencyPointsOutward(f, m.Config), .. FrameworkInInnerLayer(f, m.Config), .. DependencyCycle(f), .. UnstableDependency(f), .. UseCaseLeaksFrameworkType(f, m.Config, ix), .. NewOutsideCompositionRoot(f, m.Config),
            .. AggregateHeldByReference(f, m, ix), .. AnemicEntity(ix), .. ValueObjectWithoutValueSemantics(ix), .. DomainEventNotAFact(ix), .. RepositoryForNonRoot(ix), .. RepositoryMisplaced(m.Config, ix),
            .. TechnicalNameInDomain(m.Config, ix), .. UndeclaredContextDependency(f, m, ix), .. Drift(f, m, ix),
        ];
        return [.. all.Where(v => Reported(m, v) && (only is null || only.Contains(v.RuleId)))];
    }

    /// <summary>False for rules disabled globally or for the violation's layer.</summary>
    static bool Reported(Model m, Violation v) =>
        !m.Config.DisabledRules.Contains(v.RuleId)
        && !(v.Project is { } p && Metadata.LayerOf(m.Config, p)?.DisabledRules?.Contains(v.RuleId) == true);

    /// <summary>[AcceptViolation]s that hide nothing: no violation in <paramref name="raw"/> (rules run without accepts) has their rule and symbol.
    /// With <paramref name="only"/>, just the accepts for those rules are candidates.</summary>
    public static AcceptDecl[] StaleAccepts(Facts f, IEnumerable<Violation> raw, Rule[]? only = null)
    {
        var live = raw.Select(v => Metadata.AcceptKey(v.RuleId, v.Symbol)).ToHashSet();
        return [.. f.Annotations.Accepted.Where(a => (only is null || only.Contains(a.RuleId)) && !live.Contains(Metadata.AcceptKey(a.RuleId, a.Symbol)))];
    }

    /// <summary>StaleAccept for every stale accept; <paramref name="raw"/> must be the result of <see cref="Check(Facts, Model, string[])"/> for all rules.</summary>
    public static IEnumerable<Violation> StaleAcceptViolations(Facts f, Model m, IReadOnlyCollection<Violation> raw) =>
        StaleAccepts(f, raw).Select(a => new Violation(Rule.StaleAccept, Severity.Warning, a.At.File, a.At.Line, a.Symbol,
            $"[AcceptViolation(Rule.{a.RuleId})] on {a.Symbol} no longer matches a violation.",
            "Remove the attribute; baseline_violations removes stale accepts as well.", a.At.Project)).Where(v => Reported(m, v));

    public static readonly Rule[] DriftRules = [Rule.ModelUnknownReference, Rule.ModelUnclassifiedType, Rule.ModelUnlayeredProject];

    /// <summary>Places where the persisted model no longer describes the code. Any of these blocks the model-based tools.</summary>
    public static List<Violation> Drift(Facts f, Model m) =>
        [.. Drift(f, m, new Index(f, m)).Where(v => !m.Config.DisabledRules.Contains(v.RuleId))];

    static IEnumerable<Violation> Drift(Facts f, Model m, Index ix) => [.. ModelUnknownReference(f, m), .. ModelUnclassifiedType(m, ix), .. ModelUnlayeredProject(f, m.Config)];

    static Violation At(Rule rule, Severity s, TypeFact t, string msg, string fix) => new(rule, s, t.File, t.Line, t.Fqn, msg, fix, t.Project);
    static string? LayerName(ArchitectureConfig c, string project) => Metadata.LayerOf(c, project)?.Name;

    // Dependency Rule: source dependencies point inward (lower ring = more inner).
    static IEnumerable<Violation> DependencyPointsOutward(Facts f, ArchitectureConfig c)
    {
        foreach (var p in f.Projects)
        foreach (var to in p.References)
        {
            if (Metadata.LayerOf(c, p.Name) is not { } from || Metadata.LayerOf(c, to) is not { } target
                                                            || target.Ring <= from.Ring) continue;
            var use = f.Refs.FirstOrDefault(r => r.FromProject == p.Name && r.ToProject == to);
            yield return new(Rule.DependencyPointsOutward, Severity.Error, use?.File, use?.Line, p.Name,
                $"{p.Name} ({from.Name}) depends on {to} ({target.Name}), which is an outer layer.",
                "Invert the dependency: define an interface in the inner layer and implement it in the outer one.", p.Name);
        }
    }

    // Frameworks are details: keep configured namespaces out of inner layers.
    static IEnumerable<Violation> FrameworkInInnerLayer(Facts f, ArchitectureConfig c)
    {
        foreach (var r in f.Refs)
        {
            if (Metadata.LayerOf(c, r.FromProject) is not { } layer
                || !c.ForbiddenNamespaces.TryGetValue(layer.Name, out var banned)
                || !banned.Any(g => Metadata.Glob(g, r.ToNs))) continue;
            yield return new(Rule.FrameworkInInnerLayer, Severity.Error, r.File, r.Line, r.FromProject,
                $"{layer.Name} code uses framework namespace {r.ToNs}.",
                "Wrap the framework behind an interface owned by the inner layer; keep the framework in Infrastructure/Presentation.", r.FromProject);
        }
    }

    // ADP: no cycles. Project cycles are errors, namespace cycles warnings.
    static IEnumerable<Violation> DependencyCycle(Facts f)
    {
        foreach (var cyc in Facts.Cycles(f.ProjectGraph()))
            yield return new(Rule.DependencyCycle, Severity.Error, null, null, string.Join(" -> ", cyc),
                $"Project dependency cycle: {string.Join(", ", cyc)}.",
                "Break the cycle with dependency inversion or extract the shared abstraction into a new project.");
        foreach (var cyc in Facts.Cycles(f.NamespaceGraph()))
            yield return new(Rule.DependencyCycle, Severity.Warning, null, null, string.Join(" -> ", cyc),
                $"Namespace dependency cycle: {string.Join(", ", cyc)}.",
                "Break the cycle with dependency inversion or move the shared types to a third namespace.");
    }

    static Dictionary<string, double> Instability(Facts f)
    {
        var g = f.ProjectGraph();
        return g.Keys.ToDictionary(k => k, k =>
        {
            double ce = g[k].Count, ca = g.Count(kv => kv.Value.Contains(k));
            return ce + ca == 0 ? 0 : ce / (ce + ca);
        });
    }

    // SDP: depend in the direction of stability.
    static IEnumerable<Violation> UnstableDependency(Facts f)
    {
        var i = Instability(f);
        foreach (var p in f.Projects)
        foreach (var to in p.References.Where(i.ContainsKey))
            if (i[to] > i[p.Name] + 1e-9)
                yield return new(Rule.UnstableDependency, Severity.Warning, null, null, $"{p.Name} -> {to}",
                    $"{p.Name} (I={i[p.Name]:0.##}) depends on the less stable {to} (I={i[to]:0.##}).",
                    "Depend on an abstraction owned by the more stable side, or move the volatile code out of the dependency.", p.Name);
    }

    // Data crossing boundaries: use cases speak DTOs, not framework/persistence types.
    static IEnumerable<Violation> UseCaseLeaksFrameworkType(Facts f, ArchitectureConfig c, Index ix)
    {
        foreach (var t in ix.OfKind(ElementKind.UseCase))
        {
            if (LayerName(c, t.Project) is not { } layer || !c.ForbiddenNamespaces.TryGetValue(layer, out var banned)) continue;
            foreach (var s in t.SignatureTypes.Where(s => banned.Any(g => Metadata.Glob(g, s))))
                yield return At(Rule.UseCaseLeaksFrameworkType, Severity.Warning, t, $"Use case {t.Name} exposes {s} in its public signature.",
                    "Accept and return plain request/response DTOs.");
        }
    }

    // Main as plugin: only the composition root wires Infrastructure types with new.
    static IEnumerable<Violation> NewOutsideCompositionRoot(Facts f, ArchitectureConfig c)
    {
        if (c.CompositionRoot is null) yield break;
        foreach (var n in f.Creations)
        {
            if (n.FromProject == c.CompositionRoot || LayerName(c, n.ToProject) != "Infrastructure"
                                                   || LayerName(c, n.FromProject) == "Infrastructure") continue;
            yield return new(Rule.NewOutsideCompositionRoot, Severity.Warning, n.File, n.Line, n.FromType,
                $"{n.FromType} instantiates Infrastructure type {n.ToType} outside the composition root ({c.CompositionRoot}).",
                "Depend on an interface and let the composition root construct the implementation.", n.FromProject);
        }
    }

    // Aggregates reference other aggregates by ID, never by object.
    static IEnumerable<Violation> AggregateHeldByReference(Facts f, Model m, Index ix)
    {
        foreach (var a in m.Contexts.SelectMany(c => c.Aggregates))
        foreach (var fqn in a.Members.Prepend(a.Root).Where(ix.Types.ContainsKey))
        {
            var t = ix.Types[fqn];
            foreach (var other in t.MemberTypes.Where(x => ix.Roots.Contains(x) && x != a.Root))
                yield return At(Rule.AggregateHeldByReference, Severity.Warning, t, $"{t.Name} (aggregate {a.Root}) holds an object reference to aggregate root {other}.",
                    "Reference the other aggregate by its identity (e.g. OrderId) and accept eventual consistency.");
        }
    }

    static IEnumerable<Violation> AnemicEntity(Index ix)
    {
        foreach (var t in ix.OfKind(ElementKind.AggregateRoot).Concat(ix.OfKind(ElementKind.Entity)))
            if (t.Kind is "class" or "record" && t.MutableMembers > 0 && t.BehaviourMethods == 0)
                yield return At(Rule.AnemicEntity, Severity.Warning, t, $"{t.Name} has {t.MutableMembers} public setter(s) and no behaviour methods (anemic).",
                    "Move business rules into the entity and replace setters with intention-revealing methods.");
    }

    static IEnumerable<Violation> ValueObjectWithoutValueSemantics(Index ix)
    {
        foreach (var t in ix.OfKind(ElementKind.ValueObject))
        {
            if (t.MutableMembers > 0)
                yield return At(Rule.ValueObjectWithoutValueSemantics, Severity.Warning, t, $"Value object {t.Name} is mutable ({t.MutableMembers} public setter/field).",
                    "Make it immutable: init-only members or a positional record.");
            if (t.Kind == "class" && !t.OverridesEquals)
                yield return At(Rule.ValueObjectWithoutValueSemantics, Severity.Warning, t, $"Value object {t.Name} is a class without value equality.",
                    "Make it a record or readonly record struct, or override Equals/GetHashCode.");
        }
    }

    static IEnumerable<Violation> DomainEventNotAFact(Index ix)
    {
        foreach (var t in ix.OfKind(ElementKind.DomainEvent))
        {
            if (!Naming.IsPastTense(t.Name))
                yield return At(Rule.DomainEventNotAFact, Severity.Warning, t, $"Domain event {t.Name} is not named in past tense.",
                    "Name it after the fact that happened, e.g. OrderPlaced.");
            if (t.MutableMembers > 0)
                yield return At(Rule.DomainEventNotAFact, Severity.Warning, t, $"Domain event {t.Name} is mutable.", "Events are immutable facts: use a record with init-only members.");
        }
    }

    static IEnumerable<Violation> RepositoryForNonRoot(Index ix)
    {
        foreach (var t in ix.OfKind(ElementKind.Repository))
        foreach (var s in t.SignatureTypes.Where(s => ix.Classified.TryGetValue(s, out var k) && k.Kind == ElementKind.Entity))
            yield return At(Rule.RepositoryForNonRoot, Severity.Warning, t, $"Repository {t.Name} exposes entity {s}, which is not an aggregate root.",
                "Load and save through the aggregate root; remove the repository for inner entities.");
    }

    static IEnumerable<Violation> RepositoryMisplaced(ArchitectureConfig c, Index ix)
    {
        foreach (var t in ix.OfKind(ElementKind.Repository))
        {
            var inDomain = LayerName(c, t.Project) == "Domain";
            if (t.Kind == "interface" && !inDomain)
                yield return At(Rule.RepositoryMisplaced, Severity.Warning, t, $"Repository interface {t.Name} lives in {t.Project}, outside the Domain layer.",
                    "Define the repository interface in the domain; implement it in Infrastructure.");
            if (t.Kind != "interface" && inDomain)
                yield return At(Rule.RepositoryMisplaced, Severity.Warning, t, $"Repository implementation {t.Name} lives inside the Domain layer.",
                    "Move the implementation to Infrastructure.");
        }
    }

    static IEnumerable<Violation> TechnicalNameInDomain(ArchitectureConfig c, Index ix)
    {
        foreach (var t in ix.Types.Values.Where(t => !t.IsNested && LayerName(c, t.Project) == "Domain" && Naming.IsVague(t.Name)))
            yield return At(Rule.TechnicalNameInDomain, Severity.Warning, t, $"{t.Name} is a technical name in the domain layer.",
                "Rename after the domain concept (e.g. ClaimAdjudicator); if no domain term exists the concept may be wrong.");
    }

    // Context mapping: cross-context references need a declared relation; a declared ACL must not be bypassed.
    static IEnumerable<Violation> UndeclaredContextDependency(Facts f, Model m, Index ix)
    {
        var seen = new HashSet<(string, string)>();
        foreach (var r in f.TypeRefs)
        {
            if (ix.ContextOf(r.FromType) is not { } from || ix.ContextOf(r.ToType) is not { } to || from == to
                || !seen.Add((r.FromType, to))) continue;
            var fromCtx = m.Contexts.First(c => c.Name == from);
            var toCtx = m.Contexts.First(c => c.Name == to);
            var project = ix.Types.GetValueOrDefault(r.FromType)?.Project;
            var rel = fromCtx.Relations.FirstOrDefault(x => x.To == to)
                      ?? toCtx.Relations.FirstOrDefault(x => x.To == from && x.Pattern is ContextPattern.Partnership or ContextPattern.SharedKernel);
            if (rel is null)
                yield return new(Rule.UndeclaredContextDependency, Severity.Warning, r.File, r.Line, r.FromType,
                    $"{r.FromType} ({from}) references {r.ToType} ({to}) but {from} declares no relation to {to}.",
                    $"Declare the relation in contexts/{from}.json (and an ACL if {to}'s model must not leak in).", project);
            else if (rel.Via is { } via && ix.Types.TryGetValue(via, out var acl)
                                        && !(ix.Types.TryGetValue(r.FromType, out var ft) && ft.Namespace == acl.Namespace))
                yield return new(Rule.UndeclaredContextDependency, Severity.Warning, r.File, r.Line, r.FromType,
                    $"{r.FromType} ({from}) uses {r.ToType} ({to}) directly instead of through {via}.",
                    "Route the access through the declared anti-corruption layer.", project);
        }
    }

    static IEnumerable<Violation> ModelUnknownReference(Facts f, Model m)
    {
        foreach (var p in m.Problems ?? []) yield return p;
        if (m.Config.CompositionRoot is { } root && f.Projects.All(p => p.Name != root))
            yield return new(Rule.ModelUnknownReference, Severity.Error, $"{Metadata.Dir}/architecture.json", null, root,
                $"compositionRoot {root} is not a project in the solution.", "Fix compositionRoot in architecture.json.");
    }

    static IEnumerable<Violation> ModelUnclassifiedType(Model m, Index ix)
    {
        if (m.Contexts.Length == 0) yield break;
        foreach (var t in ix.Types.Values.Where(t => t is { IsPublic: true, IsNested: false, IsStatic: false }
                                                     && t.Kind is not ("enum" or "delegate") && LayerName(m.Config, t.Project) == "Domain"
                                                     && !t.Bases.Contains("System.Exception") && !ix.Classified.ContainsKey(t.Fqn)))
            yield return At(Rule.ModelUnclassifiedType, Severity.Error, t, $"Public domain type {t.Fqn} is not in the model.",
                "Classify it with set_classification, which adds the role attribute (see the classify prompt).");
    }

    static IEnumerable<Violation> ModelUnlayeredProject(Facts f, ArchitectureConfig c)
    {
        foreach (var p in f.Projects.Where(p => Metadata.LayerOf(c, p.Name) is null))
            yield return new(Rule.ModelUnlayeredProject, Severity.Error, $"{Metadata.Dir}/architecture.json", null, p.Name,
                $"Project {p.Name} is in no layer.", "Add the project (or a glob matching it) to a layer with set_config.");
    }

    static readonly int[] CaBands = [0, 2, 3, 5, 6, 8, 9, 10];

    /// <summary>Scores follow the skills' quick diagnostics: one point per satisfied row, mapped to the 0-10 bands (DDD adds up to 3 depth points).</summary>
    public static Scores Score(Facts f, Model m, IReadOnlyCollection<Violation> all)
    {
        bool Clean(Rule id) => all.All(v => v.RuleId != id);
        var failed = new List<string>();
        int Row(bool ok, string name) { if (!ok) failed.Add(name); return ok ? 1 : 0; }
        var ix = new Index(f, m);
        var layered = f.Projects.Any(p => Metadata.LayerOf(m.Config, p.Name) is not null);

        var ca = layered ? CaBands[
            Row(Clean(Rule.DependencyPointsOutward), "DependencyPointsOutward dependencies point inward") + Row(Clean(Rule.FrameworkInInnerLayer), "FrameworkInInnerLayer frameworks confined to outer layers")
                                                                   + Row(Clean(Rule.DependencyCycle), "DependencyCycle no dependency cycles") + Row(Clean(Rule.UnstableDependency), "UnstableDependency depend toward stability")
                                                                   + Row(Clean(Rule.UseCaseLeaksFrameworkType), "UseCaseLeaksFrameworkType use cases speak DTOs") + Row(Clean(Rule.NewOutsideCompositionRoot), "NewOutsideCompositionRoot composition root wires infrastructure")
                                                                   + Row(m.Config.CompositionRoot is not null, "composition root configured")] : 0;
        if (!layered) failed.Add("no project matches a layer: fix layers in architecture.json");

        var cores = m.Contexts.Where(c => c.Subdomain == Subdomain.Core).ToList();
        var aggregates = m.Contexts.SelectMany(c => c.Aggregates).ToList();
        var rows = Row(Clean(Rule.TechnicalNameInDomain), "TechnicalNameInDomain domain language, no technical names")
                   + Row(m.Contexts.Length > 0 && ix.Classified.Count > 0, "bounded contexts defined and types classified")
                   + Row(Clean(Rule.AggregateHeldByReference), "AggregateHeldByReference aggregates reference each other by ID")
                   + Row(Clean(Rule.AnemicEntity) && ix.Classified.Count > 0, "AnemicEntity behaviour-rich entities")
                   + Row(aggregates.Count > 0 && (aggregates.Count < 2 || aggregates.Any(a => a.Events.Length > 0)), "domain events for cross-aggregate flow")
                   + Row(Clean(Rule.UndeclaredContextDependency) && m.Contexts.Length > 0, "UndeclaredContextDependency context boundaries respected")
                   + Row(cores.Count > 0, "core subdomain identified");
        var coreRoots = cores.SelectMany(c => c.Aggregates).Select(a => a.Root).Where(ix.Types.ContainsKey).ToList();
        var depth = (coreRoots.Count > 0 && coreRoots.All(r => ix.Types[r].BehaviourMethods > 0) ? 1 : 0)
                    + (aggregates.Count > 0 && aggregates.All(a => a.Invariants.Length > 0) ? 1 : 0)
                    + (m.Contexts.Any(c => c.Glossary.Length > 0) && Clean(Rule.ModelUnknownReference) && Clean(Rule.TechnicalNameInDomain) ? 1 : 0);
        return new Scores(ca, Math.Min(10, rows + depth), [.. failed]);
    }
}

public sealed record ViolationGroup(Rule RuleId, Severity Severity, string? File, int Count);
public sealed record CheckResult(int Count, ViolationGroup[] Groups, Violation[] Violations, int Baselined, Scores Scores);

public static class Checker
{
    /// <summary>Groups always; the individual violations only with details, since a large solution produces hundreds of KB.</summary>
    /// <param name="accepted">AcceptKeys of the [AcceptViolation] attributes, see <see cref="Metadata.Accepted"/>.</param>
    public static CheckResult Run(Facts f, Model m, HashSet<string> accepted, Rule[]? only = null, bool includeBaselined = false, bool details = false)
    {
        var all = Rules.Check(f, m);
        var shown = all.Concat(Rules.StaleAcceptViolations(f, m, all)).Where(v => only is null || only.Contains(v.RuleId)).ToList();
        var fresh = shown.Where(v => !accepted.Contains(Metadata.AcceptKey(v.RuleId, v.Symbol))).ToList();
        var list = includeBaselined ? shown : fresh;
        var groups = list.GroupBy(v => (v.RuleId, v.Severity, v.File)).Select(g => new ViolationGroup(g.Key.RuleId, g.Key.Severity, g.Key.File, g.Count()))
            .OrderByDescending(g => g.Count).ThenBy(g => g.RuleId).ToArray();
        return new(list.Count, groups, details ? [.. list] : [], shown.Count - fresh.Count, Rules.Score(f, m, all));
    }
}