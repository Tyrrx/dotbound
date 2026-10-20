namespace Core;

public sealed record Suggestion(string Symbol, ElementKind? Kind, string? Layer, double Confidence, string Reason);

/// <summary>Heuristic role guesses. Never decides anything: the agent confirms with set_classification.</summary>
public static class Suggest
{
    public static Suggestion[] For(Facts f, Model m, string? scope, bool includeClassified)
    {
        var ix = new Index(f, m);
        var repos = ix.Types.Values.Where(t => t.Name.EndsWith("Repository") && t.Kind is "interface" or "class").ToList();
        var rootCandidates = repos
            .SelectMany(r => r.SignatureTypes.Where(s => ix.Types.TryGetValue(s, out var x) && x.HasId).Select(s => (Root: s, Repo: r.Name)))
            .GroupBy(x => x.Root).ToDictionary(g => g.Key, g => g.First().Repo);

        IEnumerable<Suggestion> Run()
        {
            foreach (var t in ix.Types.Values.Where(t => t is { IsPublic: true, IsNested: false } && t.Kind != "enum" && t.Kind != "delegate"))
            {
                if (scope is not null && !(Metadata.Glob(scope, t.Project) || Metadata.Glob(scope, t.Namespace) || Metadata.Glob(scope, t.Fqn))) continue;
                if (!includeClassified && ix.Classified.ContainsKey(t.Fqn)) continue;
                var layer = Metadata.LayerOf(m.Config, t.Project)?.Name;
                Suggestion S(ElementKind k, double c, string why) => new(t.Fqn, k, layer, c, why);

                if (t.Name.EndsWith("Repository")) yield return S(ElementKind.Repository, 0.9, "name ends with Repository");
                else if (rootCandidates.TryGetValue(t.Fqn, out var repo)) yield return S(ElementKind.AggregateRoot, 0.8, $"has an identity and is exposed by {repo}");
                else if (t.Bases.Any(b => b.EndsWith("DomainEvent") || b.EndsWith("INotification")) || (t.Name.EndsWith("Event") && Naming.IsPastTense(t.Name)))
                    yield return S(ElementKind.DomainEvent, 0.8, "event base type or name");
                else if (layer == "Domain" && t.Kind is "record" or "class" && t.MutableMembers == 0 && !t.HasId && Naming.IsPastTense(t.Name))
                    yield return S(ElementKind.DomainEvent, 0.6, "immutable, identity-less and named in past tense");
                else if (layer == "Application" && new[] { "Handler", "UseCase", "Interactor" }.Any(t.Name.EndsWith))
                    yield return S(ElementKind.UseCase, 0.7, "application type named like a use case");
                else if (new[] { "Dto", "Request", "Response", "ViewModel" }.Any(t.Name.EndsWith))
                    yield return S(ElementKind.Dto, 0.7, "name marks a data transfer object");
                else if (layer == "Infrastructure" && t.Kind == "class" && !t.IsAbstract
                         && t.Bases.FirstOrDefault(b => ix.Types.TryGetValue(b, out var i) && Metadata.LayerOf(m.Config, i.Project) is { Ring: < 2 }) is { } port)
                    yield return S(ElementKind.Adapter, 0.6, $"infrastructure class implementing inner-layer {port}");
                else if (layer == "Application" && t.Kind == "interface") yield return S(ElementKind.Port, 0.5, "interface owned by the application layer");
                else if (layer == "Domain")
                {
                    if (t.Kind is "record" or "struct" or "record struct" && !t.HasId && t.MutableMembers == 0)
                        yield return S(ElementKind.ValueObject, 0.7, "immutable, no identity");
                    else if (t.Name.EndsWith("Service")) yield return S(ElementKind.DomainService, 0.5, "domain type named Service");
                    else if (t.Kind is "class" or "record" && t.HasId && t.BehaviourMethods > 0) yield return S(ElementKind.Entity, 0.6, "has identity and behaviour");
                    else if (t.HasId) yield return S(ElementKind.Entity, 0.4, "has identity but no behaviour");
                }
            }
        }
        return [.. Run().OrderByDescending(s => s.Confidence).ThenBy(s => s.Symbol)];
    }
}