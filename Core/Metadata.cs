using System.Text.RegularExpressions;

namespace Core;

/// <param name="DisabledRules">Rules not reported for code in this layer (e.g. CA006 for tests). Drift rules cannot be disabled per layer.</param>
public sealed record Layer(string Name, int Ring, string[] Projects, string[]? DisabledRules = null);

public sealed record ArchitectureConfig(
    int SchemaVersion,
    string Solution,
    string? CompositionRoot,
    Layer[] Layers,
    Dictionary<string, string[]> ForbiddenNamespaces,
    string[] DisabledRules);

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
public sealed record Baseline(int SchemaVersion, string[] Fingerprints);
/// <summary>Upsert input: scalars given replace, arrays are merged by key, Remove deletes entries by key.</summary>
public sealed record ContextPatch(string Name, Subdomain? Subdomain = null, string? Vision = null, string[]? Namespaces = null,
    Aggregate[]? Aggregates = null, Element[]? Elements = null, GlossaryTerm[]? Glossary = null, Relation[]? Relations = null,
    string[]? Remove = null);

public sealed record ClassificationEntry(string Symbol, string Context, ElementKind Kind);

/// <summary>Everything committed under .architecture/ that the rules need.</summary>
public sealed record Model(ArchitectureConfig Config, BoundedContext[] Contexts);

public static class Metadata
{
    public const string Dir = ".architecture";

    public static string Fingerprint(Violation v) => $"{v.RuleId}|{v.File}|{v.Symbol}|{v.Message}";

    public static bool Glob(string pattern, string text) =>
        Regex.IsMatch(text, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$");

    public static Layer? LayerOf(ArchitectureConfig c, string project) =>
        c.Layers.FirstOrDefault(l => l.Projects.Any(g => Glob(g, project)));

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
                throw new ArgumentException($"{e.Symbol} is declared by aggregate {owner.Root}; change it with upsert_context instead.");
            if (!result.Any(c => c.Name == e.Context))
                throw new ArgumentException($"Unknown context '{e.Context}'. Create it with upsert_context first.");
            result = [.. result.Select(c => c.Name == e.Context
                ? c with { Elements = [.. c.Elements.Where(x => x.Symbol != e.Symbol), new Element(e.Symbol, e.Kind)] }
                : c with { Elements = [.. c.Elements.Where(x => x.Symbol != e.Symbol)] })];
        }
        return result;
    }

    /// <summary>Rewrites type names everywhere in the contexts: the metadata half of a code move or rename.</summary>
    public static BoundedContext[] RenameSymbols(BoundedContext[] contexts, IReadOnlyDictionary<string, string> map)
    {
        string R(string s) => map.GetValueOrDefault(s, s);
        string[] All(string[] xs) => [.. xs.Select(R)];
        return [.. contexts.Select(c => c with
        {
            Aggregates = [.. c.Aggregates.Select(a => a with
            {
                Root = R(a.Root), Members = All(a.Members), Events = All(a.Events), Repository = a.Repository is null ? null : R(a.Repository),
            })],
            Elements = [.. c.Elements.Select(e => e with { Symbol = R(e.Symbol) })],
            Glossary = [.. c.Glossary.Select(g => g with { Symbols = All(g.Symbols) })],
            Relations = [.. c.Relations.Select(r => r with { Via = r.Via is null ? null : R(r.Via) })],
        })];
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
}