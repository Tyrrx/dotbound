using System;
using System.Diagnostics;

// The architecture model of a solution, written next to the code it describes. dotnet-architecture-mcp reads these attributes
// from source with Roslyn. [Conditional] keeps them out of the compiled assemblies: they cost nothing at runtime.
// Solution-wide settings (forbidden namespaces, globally disabled rules, context map, decisions) live in .architecture/architecture.json.
namespace Architecture;

public enum Subdomain { Core, Supporting, Generic }

/// <summary>Declares a bounded context, usually in the project that holds its domain model. Types join it by naming it,
/// by living in one of its <see cref="Namespaces"/>, or by being in the only project that declares a context.</summary>
[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class BoundedContextAttribute(string name, Subdomain subdomain) : Attribute
{
    public string Name { get; } = name;
    public Subdomain Subdomain { get; } = subdomain;
    public string? Vision { get; set; }
    /// <summary>Namespace globs (<c>*</c> wildcard) whose types belong to this context.</summary>
    public string[]? Namespaces { get; set; }
}

/// <summary>Base of the DDD/Clean roles. <paramref name="context"/> is needed only when it cannot be inferred.</summary>
public abstract class RoleAttribute(string? context) : Attribute
{
    public string? Context { get; } = context;
}

/// <summary>Root of an aggregate; it owns the aggregate's boundary.</summary>
[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class AggregateRootAttribute(string? context = null) : RoleAttribute(context)
{
    /// <summary>Entities inside the aggregate besides the root.</summary>
    public Type[]? Members { get; set; }
    public string[]? Invariants { get; set; }
    public Type[]? Events { get; set; }
    public Type? Repository { get; set; }
}

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class EntityAttribute(string? context = null) : RoleAttribute(context);

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class ValueObjectAttribute(string? context = null) : RoleAttribute(context);

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class DomainEventAttribute(string? context = null) : RoleAttribute(context);

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class DomainServiceAttribute(string? context = null) : RoleAttribute(context);

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class RepositoryAttribute(string? context = null) : RoleAttribute(context);

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class UseCaseAttribute(string? context = null) : RoleAttribute(context);

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class PortAttribute(string? context = null) : RoleAttribute(context);

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class AdapterAttribute(string? context = null) : RoleAttribute(context);

[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types)]
public sealed class DtoAttribute(string? context = null) : RoleAttribute(context);

/// <summary>A term of the ubiquitous language. On a type the type is one of its symbols; on the assembly list them in <see cref="Symbols"/>.</summary>
[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types | AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class GlossaryTermAttribute(string term, string meaning) : Attribute
{
    public string Term { get; } = term;
    public string Meaning { get; } = meaning;
    public string? Context { get; set; }
    public Type[]? Symbols { get; set; }
}

/// <summary>The rules dotnet-architecture-mcp checks; see arch://rules for what each one flags.</summary>
public enum Rule
{
    DependencyPointsOutward, FrameworkInInnerLayer, DependencyCycle, UnstableDependency, UseCaseLeaksFrameworkType, NewOutsideCompositionRoot,
    AggregateHeldByReference, AnemicEntity, ValueObjectWithoutValueSemantics, DomainEventNotAFact, RepositoryForNonRoot, RepositoryMisplaced,
    TechnicalNameInDomain, UndeclaredContextDependency,
    ModelUnknownReference, ModelUnclassifiedType, ModelUnlayeredProject,
    StaleAccept,
}

/// <summary>Puts the project into a layer. Every project of a layer declares the same <paramref name="name"/>, <paramref name="ring"/>
/// (0 is the innermost) and <see cref="DisabledRules"/>.</summary>
[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(AttributeTargets.Assembly)]
public sealed class LayerAttribute(string name, int ring) : Attribute
{
    public string Name { get; } = name;
    public int Ring { get; } = ring;
    /// <summary>Rules not reported for code in this layer, e.g. NewOutsideCompositionRoot for tests. Model drift rules cannot be disabled.</summary>
    public Rule[]? DisabledRules { get; set; }
}

/// <summary>Marks the project that wires the application together; it may instantiate Infrastructure types.</summary>
[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(AttributeTargets.Assembly)]
public sealed class CompositionRootAttribute : Attribute;

/// <summary>Accepted debt: violations of <paramref name="rule"/> on this type (or, on the assembly, on <see cref="Target"/>
/// or the project itself) are not reported by default.</summary>
[Conditional("ARCHITECTURE_ANNOTATIONS"), AttributeUsage(Targets.Types | AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class AcceptViolationAttribute(Rule rule) : Attribute
{
    public Rule Rule { get; } = rule;
    public string? Justification { get; set; }
    /// <summary>The violation's symbol when it is not the annotated type or project, e.g. a namespace or <c>A -> B</c>.</summary>
    public string? Target { get; set; }
}

static class Targets
{
    public const AttributeTargets Types = AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface
                                          | AttributeTargets.Enum | AttributeTargets.Delegate;
}
