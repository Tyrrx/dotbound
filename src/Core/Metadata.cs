using System.Text.RegularExpressions;

namespace Core;

/// <summary>A layer as declared by the [assembly: Layer] attributes; <paramref name="Projects"/> are project names, or globs in <see cref="Metadata.DefaultLayers"/>.</summary>
/// <param name="DisabledRules">Rules not reported for code in this layer (e.g. NewOutsideCompositionRoot for tests). Drift rules cannot be disabled per layer.</param>
/// <param name="ForbiddenNamespaces">Namespace globs that code in this layer must not use.</param>
public sealed record Layer(string Name, int Ring, string[] Projects, Rule[]? DisabledRules = null, string[]? ForbiddenNamespaces = null);

/// <summary>The optional .architecture/architecture.json: the rules turned off for the whole solution (drift rules included).</summary>
public sealed record ArchitectureConfig(Rule[] DisabledRules)
{
    public static readonly ArchitectureConfig None = new([]);
}

public enum ElementKind { AggregateRoot, Entity, ValueObject, DomainEvent, DomainService, Repository, UseCase, Port, Adapter, Dto }
public enum Subdomain { Core, Supporting, Generic }
public enum ContextPattern { Partnership, SharedKernel, CustomerSupplier, Conformist, AntiCorruptionLayer, OpenHostService, PublishedLanguage, SeparateWays, BigBallOfMud }

public sealed record Aggregate(string Root, string[] Members, string[] Invariants, string[] Events, string? Repository);
public sealed record Element(string Symbol, ElementKind Kind);
public sealed record GlossaryTerm(string Term, string Meaning, string[] Symbols);
public sealed record Relation(string To, ContextPattern Pattern, string? Via);

public sealed record BoundedContext(
    string Name, Subdomain Subdomain, string? Vision, string[] Namespaces,
    Aggregate[] Aggregates, Element[] Elements, GlossaryTerm[] Glossary, Relation[] Relations);

public sealed record Adr(int Id, string Date, string Title, string Status, string Context, string Decision, string Consequences, string[] Alternatives);
/// <summary>Upsert input: scalars given replace, arrays are merged by key, Remove deletes entries by key.</summary>
public sealed record ContextPatch(string Name, Subdomain? Subdomain = null, string? Vision = null, string[]? Namespaces = null,
    Aggregate[]? Aggregates = null, Element[]? Elements = null, GlossaryTerm[]? Glossary = null, Relation[]? Relations = null,
    string[]? Remove = null);

public sealed record ClassificationEntry(string Symbol, string Context, ElementKind Kind);

/// <summary>The architecture model the rules need: the optional architecture.json plus the layers, composition roots and contexts materialized from the attributes.</summary>
/// <param name="Problems">ModelUnknownReference drift found while materializing (unresolved names and typeof arguments).</param>
public sealed record Model(ArchitectureConfig Config, Layer[] Layers, string[] CompositionRoots, BoundedContext[] Contexts, Violation[]? Problems = null);

public static class Metadata
{
    public const string Dir = ".architecture";
    /// <summary>Holds a project's assembly-level architecture attributes, created next to the project file when needed.</summary>
    public const string AnnotationsFile = "ArchitectureAnnotations.cs";

    /// <summary>The project's <see cref="AnnotationsFile"/>, relative to the solution directory.</summary>
    public static string AnnotationsPath(ProjectFact p) => p.Dir is "" or "." ? AnnotationsFile : $"{p.Dir}/{AnnotationsFile}";

    public static string Fingerprint(Violation v) => $"{v.RuleId}|{v.File}|{v.Symbol}|{v.Message}";

    /// <summary>What [AcceptViolation] matches: every violation of the rule on the symbol.</summary>
    public static string AcceptKey(Rule ruleId, string symbol) => $"{ruleId}|{symbol}";

    public static HashSet<string> Accepted(Facts f) => [.. f.Annotations.Accepted.Select(a => AcceptKey(a.RuleId, a.Symbol))];

    public static bool Glob(string pattern, string text) =>
        Regex.IsMatch(text, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$");

    public static Layer? LayerOf(Model m, string project) => m.Layers.FirstOrDefault(l => l.Projects.Contains(project));

    static readonly string[] DefaultForbidden = ["Microsoft.EntityFrameworkCore*", "Microsoft.AspNetCore*"];

    /// <summary>The layers init_metadata declares, by project-name glob, and the projects that may be the composition root.</summary>
    public static readonly Layer[] DefaultLayers =
    [
        new("Domain", 0, ["*.Domain"], ForbiddenNamespaces: DefaultForbidden),
        new("Application", 1, ["*.Application"], ForbiddenNamespaces: DefaultForbidden),
        new("Infrastructure", 2, ["*.Infrastructure"]),
        new("Presentation", 2, ["*.Api", "*.Web", "*.UI", "*.Presentation"]),
        new("Tests", 3, ["*.Tests", "*.Test", "*.Specs"], [Rule.NewOutsideCompositionRoot]),
    ];

    /// <summary>Applies a patch to the stored context (null for a new one): entries are replaced or appended by key, Remove drops keys.</summary>
    public static BoundedContext Merge(BoundedContext? old, ContextPatch p)
    {
        var remove = p.Remove ?? [];
        T[] Upsert<T>(T[]? have, T[]? add, Func<T, string> key)
        {
            var result = (have ?? []).Where(x => !remove.Contains(key(x))).ToList();
            foreach (var x in add ?? [])
                if (result.FindIndex(y => key(y) == key(x)) is var i and >= 0) result[i] = x;
                else result.Add(x);
            return [.. result];
        }
        if (old is null && p.Subdomain is null) throw new ArgumentException($"Context '{p.Name}' is new; subdomain is required.");
        var stale = remove.Where(k => old is null || !old.Namespaces.Contains(k) && !old.Aggregates.Any(a => a.Root == k)
            && !old.Elements.Any(e => e.Symbol == k) && !old.Glossary.Any(g => g.Term == k) && !old.Relations.Any(r => r.To == k)).ToArray();
        if (stale.Length > 0) throw new ArgumentException($"Nothing to remove in '{p.Name}' for: " + string.Join(", ", stale));
        return new(p.Name, p.Subdomain ?? old!.Subdomain, p.Vision ?? old?.Vision,
            Upsert(old?.Namespaces, p.Namespaces, x => x),
            Upsert(old?.Aggregates, p.Aggregates, a => a.Root),
            Upsert(old?.Elements, p.Elements, e => e.Symbol),
            Upsert(old?.Glossary, p.Glossary, g => g.Term),
            Upsert(old?.Relations, p.Relations, r => r.To));
    }

    /// <summary>Moves each symbol into its target context's Elements (removing it from other contexts' Elements).</summary>
    public static BoundedContext[] ApplyClassification(BoundedContext[] contexts, IEnumerable<ClassificationEntry> entries)
    {
        var result = contexts;
        foreach (var e in entries)
        {
            var owner = result.SelectMany(c => c.Aggregates).FirstOrDefault(a =>
                a.Root == e.Symbol || a.Repository == e.Symbol || a.Members.Contains(e.Symbol) || a.Events.Contains(e.Symbol));
            if (owner is not null)
                throw new ArgumentException($"{e.Symbol} is declared by aggregate {owner.Root}; edit the [AggregateRoot] attribute on {owner.Root} instead.");
            if (!result.Any(c => c.Name == e.Context))
                throw new ArgumentException($"Unknown context '{e.Context}'. Declare it first: [assembly: BoundedContext(\"{e.Context}\", Subdomain.Core)].");
            result = [.. result.Select(c => c.Name == e.Context
                ? c with { Elements = [.. c.Elements.Where(x => x.Symbol != e.Symbol), new Element(e.Symbol, e.Kind)] }
                : c with { Elements = [.. c.Elements.Where(x => x.Symbol != e.Symbol)] })];
        }
        return result;
    }

    /// <summary>All type names a context refers to; each must resolve to a source type.</summary>
    public static IEnumerable<string> Symbols(BoundedContext c) =>
        c.Aggregates.SelectMany(a => new[] { a.Root, a.Repository }.Concat(a.Members).Concat(a.Events))
            .Concat(c.Elements.Select(e => e.Symbol))
            .Concat(c.Glossary.SelectMany(g => g.Symbols))
            .Concat(c.Relations.Select(r => r.Via))
            .OfType<string>();

    public static string[] Unresolved(Facts f, IEnumerable<BoundedContext> contexts)
    {
        var known = f.Types.Select(t => t.Fqn).ToHashSet();
        return [.. contexts.SelectMany(c => Symbols(c).Where(s => !known.Contains(s)).Select(s => $"{c.Name}: {s}")).Distinct()];
    }

    /// <summary>The context a type joins without naming one: a context whose namespaces match, else the only context its project declares.</summary>
    public static string? InferContext(Facts f, string project, string? ns)
    {
        var decls = f.Annotations.Contexts;
        if (ns is not null && decls.FirstOrDefault(c => c.Namespaces.Any(g => Glob(g, ns))) is { } byNs) return byNs.Name;
        return decls.Where(c => c.At.Project == project).Select(c => c.Name).Distinct().ToArray() is [var only] ? only : null;
    }

    /// <summary>Builds the model from the attributes in the code and the globally disabled rules. Whatever does not resolve
    /// (unknown context names, typeof of non-solution types, unplaceable types) becomes ModelUnknownReference in <see cref="Model.Problems"/>.</summary>
    public static Model Materialize(Facts f, ArchitectureConfig config)
    {
        var a = f.Annotations;
        var problems = new List<Violation>();
        void Bad(Site at, string symbol, string msg, string fix) => problems.Add(new(Rule.ModelUnknownReference, Severity.Error, at.File, at.Line, symbol, msg, fix, at.Project));

        foreach (var e in a.Errors) Bad(e.At, e.Symbol, e.Message, "Point the attribute at an existing source type or remove the argument.");
        var known = f.Types.Select(t => t.Fqn).ToHashSet();
        var types = f.Types.DistinctBy(t => t.Fqn).ToDictionary(t => t.Fqn);
        var declared = new Dictionary<string, ContextDecl>();
        foreach (var d in a.Contexts)
            if (!declared.TryAdd(d.Name, d))
                Bad(d.At, d.Name, $"Context {d.Name} is declared twice (first at {declared[d.Name].At.File}:{declared[d.Name].At.Line}).",
                    "Keep a single [assembly: BoundedContext] per context.");

        string? Place(string? named, string? type, Site at, string what)
        {
            if (named is not null)
            {
                if (declared.ContainsKey(named)) return named;
                Bad(at, type ?? what, $"{what} names context {named}, which is not declared.",
                    $"Declare it with [assembly: BoundedContext(\"{named}\", Subdomain.Core)] or fix the name.");
                return null;
            }
            if (InferContext(f, at.Project, type is null ? null : types.GetValueOrDefault(type)?.Namespace) is { } inferred) return inferred;
            Bad(at, type ?? what, $"Cannot tell which bounded context {what} belongs to.",
                "Name the context in the attribute, e.g. [ValueObject(\"Ordering\")], or add the namespace to the context's Namespaces.");
            return null;
        }

        void Resolve(Site at, string owner, IEnumerable<string?> symbols)
        {
            foreach (var s in symbols.OfType<string>().Where(s => !known.Contains(s)))
                Bad(at, s, $"{owner} refers to {s}, which is not a type in the solution.", "Point the typeof at a source type or remove it.");
        }

        var aggregates = declared.Keys.ToDictionary(k => k, _ => new List<Aggregate>());
        var elements = declared.Keys.ToDictionary(k => k, _ => new List<Element>());
        var glossary = declared.Keys.ToDictionary(k => k, _ => new List<GlossaryTerm>());
        foreach (var r in a.Roles)
        {
            Resolve(r.At, r.Type, [.. r.Members, .. r.Events, r.Repository]);
            if (Place(r.Context, r.Type, r.At, r.Type) is not { } ctx) continue;
            if (r.Kind == ElementKind.AggregateRoot) aggregates[ctx].Add(new(r.Type, r.Members, r.Invariants, r.Events, r.Repository));
            else elements[ctx].Add(new(r.Type, r.Kind));
        }
        foreach (var t in a.Terms)
        {
            Resolve(t.At, $"Glossary term {t.Term}", t.Symbols);
            if (Place(t.Context, t.Type, t.At, $"glossary term {t.Term}") is { } ctx) glossary[ctx].Add(new(t.Term, t.Meaning, t.Symbols));
        }

        var relations = declared.Keys.ToDictionary(k => k, _ => new List<Relation>());
        foreach (var r in a.Relations)
        {
            Resolve(r.At, $"ContextRelation {r.From} -> {r.To}", [r.Via]);
            var unknown = new[] { r.From, r.To }.Where(n => !declared.ContainsKey(n)).Distinct().ToArray();
            foreach (var n in unknown)
                Bad(r.At, n, $"ContextRelation names context {n}, which is not declared.",
                    $"Declare it with [assembly: BoundedContext(\"{n}\", Subdomain.Core)] or fix the name.");
            if (unknown.Length == 0) relations[r.From].Add(new(r.To, r.Pattern, r.Via));
        }

        var layers = new List<Layer>();
        foreach (var g in a.Layers.GroupBy(l => l.Name))
        {
            var first = g.First();
            static string[] Forbidden(LayerDecl d) => [.. (d.ForbiddenNamespaces ?? []).Distinct().Order()];
            foreach (var d in g.Where(d => d.Ring != first.Ring || !d.DisabledRules.Order().SequenceEqual(first.DisabledRules.Order())
                                           || !Forbidden(d).SequenceEqual(Forbidden(first))))
                Bad(d.At, d.Name, $"Layer {d.Name} is declared with a different ring, disabled rules or forbidden namespaces than at {first.At.File}:{first.At.Line}.",
                    "Declare the layer the same way in every project.");
            foreach (var d in g.Where(d => d.DisabledRules.Any(Rules.DriftRules.Contains)))
                Bad(d.At, d.Name, $"Layer {d.Name} disables a model drift rule.", "Remove it from DisabledRules and repair the model instead.");
            layers.Add(new(g.Key, first.Ring, [.. g.Select(d => d.At.Project).Distinct()], first.DisabledRules.Length == 0 ? null : first.DisabledRules,
                first.ForbiddenNamespaces is { Length: > 0 } forbidden ? forbidden : null));
        }

        var contexts = declared.Values.OrderBy(d => d.Name, StringComparer.Ordinal).Select(d => new BoundedContext(d.Name, d.Subdomain, d.Vision, d.Namespaces,
            [.. aggregates[d.Name]], [.. elements[d.Name]], [.. glossary[d.Name]], [.. relations[d.Name]])).ToArray();
        return new(config, [.. layers], [.. a.CompositionRoots.Select(s => s.Project).Distinct()], contexts, [.. problems]);
    }
}
