namespace Core;

/// <summary>Where an attribute was applied; File is relative to the solution directory.</summary>
public sealed record Site(string Project, string File, int Line);

public sealed record ContextDecl(string Name, Subdomain Subdomain, string? Vision, string[] Namespaces, Site At);

/// <summary>A role attribute on <paramref name="Type"/>; the aggregate fields are set only for AggregateRoot.</summary>
public sealed record RoleDecl(string Type, ElementKind Kind, string? Context, string[] Members, string[] Invariants, string[] Events, string? Repository, Site At);

/// <summary>A glossary term; <paramref name="Type"/> is the annotated type, null on the assembly.</summary>
public sealed record TermDecl(string Term, string Meaning, string? Context, string[] Symbols, string? Type, Site At);

/// <summary>Accepted violations of <paramref name="RuleId"/> on <paramref name="Symbol"/> (a type, project, namespace or edge).</summary>
public sealed record AcceptDecl(Rule RuleId, string Symbol, string? Justification, Site At);

/// <summary>An [assembly: Layer] on project <c>At.Project</c>.</summary>
public sealed record LayerDecl(string Name, int Ring, Rule[] DisabledRules, Site At, string[]? ForbiddenNamespaces = null);

/// <summary>An [assembly: ContextRelation]: context <paramref name="From"/> uses <paramref name="To"/>.</summary>
public sealed record RelationDecl(string From, string To, ContextPattern Pattern, string? Via, Site At);

/// <summary>An attribute argument that does not resolve, e.g. typeof of a type that no longer exists.</summary>
public sealed record AnnotationError(string Symbol, string Message, Site At);

/// <summary>The architecture attributes found in the source, as written (contexts not yet resolved).</summary>
/// <param name="CompositionRoots">Where [assembly: CompositionRoot] is applied.</param>
public sealed record Annotations(ContextDecl[] Contexts, RoleDecl[] Roles, TermDecl[] Terms, AcceptDecl[] Accepted, AnnotationError[] Errors,
    LayerDecl[] Layers, Site[] CompositionRoots, RelationDecl[] Relations)
{
    public static readonly Annotations None = new([], [], [], [], [], [], [], []);
}
