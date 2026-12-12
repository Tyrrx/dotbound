using Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

namespace Infrastructure;

/// <summary>Extracts <see cref="Facts"/> from a Roslyn solution.</summary>
public static class FactExtractor
{
    static readonly SymbolDisplayFormat Plain = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.None);

    static string Fmt(ITypeSymbol t) => t.OriginalDefinition.ToDisplayString(Plain);

    static INamedTypeSymbol Outermost(INamedTypeSymbol t) { while (t.ContainingType is { } o) t = o; return t; }

    /// <summary>Collects named types in a type expression, unwrapping arrays and generic arguments.</summary>
    static void Collect(ITypeSymbol? t, HashSet<string> acc)
    {
        switch (t)
        {
            case IArrayTypeSymbol a: Collect(a.ElementType, acc); break;
            case INamedTypeSymbol n:
                if (n.SpecialType == SpecialType.None) acc.Add(Fmt(n));
                foreach (var x in n.TypeArguments) Collect(x, acc);
                break;
        }
    }

    static readonly HashSet<string> ObjectMethods = ["ToString", "Equals", "GetHashCode", "Deconstruct", "CompareTo", "GetType"];

    static TypeFact BuildType(INamedTypeSymbol t, string project, string root)
    {
        int mutable = 0, behaviour = 0;
        var hasId = false;
        HashSet<string> memberTypes = [], sig = [];
        foreach (var m in t.GetMembers())
        {
            switch (m)
            {
                case IPropertySymbol { IsStatic: false, IsIndexer: false } p when p.Name != "EqualityContract":
                    Collect(p.Type, memberTypes);
                    if (p.DeclaredAccessibility == Accessibility.Public)
                    {
                        Collect(p.Type, sig);
                        if (p.SetMethod is { IsInitOnly: false }) mutable++;
                    }
                    if (p.Name == "Id" || p.Name == t.Name + "Id") hasId = true;
                    break;
                case IFieldSymbol { AssociatedSymbol: null, IsStatic: false, IsConst: false } f when t.TypeKind != TypeKind.Enum:
                    Collect(f.Type, memberTypes);
                    if (f.DeclaredAccessibility == Accessibility.Public)
                    {
                        Collect(f.Type, sig);
                        if (!f.IsReadOnly) mutable++;
                    }
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Public, IsImplicitlyDeclared: false } ms:
                    Collect(ms.ReturnType, sig);
                    foreach (var prm in ms.Parameters) Collect(prm.Type, sig);
                    if (!ms.IsStatic && !ObjectMethods.Contains(ms.Name)) behaviour++;
                    break;
            }
        }
        HashSet<string> bases = [];
        if (t.BaseType is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum or SpecialType.System_MulticastDelegate) } b)
            bases.Add(Fmt(b));
        foreach (var i in t.AllInterfaces) bases.Add(Fmt(i));
        var loc = t.Locations.First(l => l.IsInSource);
        var kind = t.TypeKind switch
        {
            TypeKind.Interface => "interface",
            TypeKind.Enum => "enum",
            TypeKind.Delegate => "delegate",
            TypeKind.Struct => t.IsRecord ? "record struct" : "struct",
            _ => t.IsRecord ? "record" : "class",
        };
        return new TypeFact(Fmt(t), t.Name, t.ContainingNamespace?.ToDisplayString() ?? "", project, kind,
            t.DeclaredAccessibility == Accessibility.Public, t.ContainingType is not null, t.IsAbstract, t.IsStatic, t.IsRecord, t.IsReadOnly,
            [.. bases], mutable, behaviour, hasId, t.GetMembers("Equals").OfType<IMethodSymbol>().Any(m => !m.IsImplicitlyDeclared),
            [.. memberTypes], [.. sig],
            Path.GetRelativePath(root, loc.GetLineSpan().Path).Replace('\\', '/'), loc.GetLineSpan().StartLinePosition.Line + 1);
    }

    /// <summary>The project defining the architecture attributes is tooling, not part of the analysed architecture.</summary>
    const string AttributesProject = "Architecture.Attributes";

    static readonly Dictionary<string, ElementKind> Roles = Enum.GetValues<ElementKind>().ToDictionary(k => k.ToString());

    sealed class Found
    {
        public readonly List<ContextDecl> Contexts = [];
        public readonly List<RoleDecl> Roles = [];
        public readonly List<TermDecl> Terms = [];
        public readonly List<AcceptDecl> Accepted = [];
        public readonly List<AnnotationError> Errors = [];
        public readonly List<LayerDecl> Layers = [];
        public readonly List<Site> CompositionRoots = [];
        public readonly List<RelationDecl> Relations = [];
        public Annotations ToAnnotations() => new([.. Contexts], [.. Roles], [.. Terms], [.. Accepted], [.. Errors], [.. Layers], [.. CompositionRoots], [.. Relations]);
    }

    /// <summary>Reads one attribute if it is an architecture attribute (namespace <c>Architecture</c>); <paramref name="type"/> is null on the assembly.</summary>
    static void Read(AttributeData a, INamedTypeSymbol? type, Compilation comp, string project, string root, Found acc)
    {
        if (a.AttributeClass is not { ContainingNamespace: { Name: "Architecture", ContainingNamespace.IsGlobalNamespace: true } } cls
            || !cls.Name.EndsWith("Attribute") || a.ApplicationSyntaxReference?.GetSyntax() is not AttributeSyntax syntax) return;
        var name = cls.Name[..^"Attribute".Length];
        var span = syntax.GetLocation().GetLineSpan();
        var at = new Site(project, Path.GetRelativePath(root, span.Path).Replace('\\', '/'), span.StartLinePosition.Line + 1);

        // typeof of a type that does not exist is dropped from AttributeData, so look at the syntax
        var model = comp.GetSemanticModel(syntax.SyntaxTree);
        foreach (var x in syntax.DescendantNodes().OfType<TypeOfExpressionSyntax>().Where(x => model.GetTypeInfo(x.Type).Type is null or { TypeKind: TypeKind.Error }))
            acc.Errors.Add(new($"typeof({x.Type})", $"[{name}] refers to {x.Type}, which does not exist.", at));

        var ctor = a.ConstructorArguments;
        string? Pos(int i) => ctor.Length > i && ctor[i].Kind != TypedConstantKind.Array ? ctor[i].Value as string : null;
        TypedConstant? Arg(string n) => a.NamedArguments.FirstOrDefault(x => x.Key == n) is { Key: not null } kv ? kv.Value : null;
        string? Str(TypedConstant? v) => v is { Kind: not TypedConstantKind.Array, Value: string x } ? x : null;
        string[] Strs(TypedConstant? v) => v is { Kind: TypedConstantKind.Array, IsNull: false } x ? [.. x.Values.Select(e => e.Value as string).OfType<string>()] : [];
        string? Type(TypedConstant? v) => v is { Value: ITypeSymbol { TypeKind: not TypeKind.Error } t } ? Fmt(t) : null;
        string[] Types(TypedConstant? v) => v is { Kind: TypedConstantKind.Array, IsNull: false } x ? [.. x.Values.Select(e => Type(e)).OfType<string>()] : [];
        var self = type is null ? null : Fmt(type);
        // by member name, not value: the user's attributes version may order the enum differently
        Rule? RuleOf(TypedConstant c)
        {
            var member = (c.Type as INamedTypeSymbol)?.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(x => Equals(x.ConstantValue, c.Value))?.Name;
            if (Enum.TryParse<Rule>(member, out var rule)) return rule;
            acc.Errors.Add(new(member ?? $"{c.Value}", $"[{name}] names rule {member ?? $"{c.Value}"}, which this tool does not know.", at));
            return null;
        }

        switch (name)
        {
            case "BoundedContext" when Pos(0) is { } context && ctor.Length == 2 && ctor[1].Value is int subdomain:
                acc.Contexts.Add(new(context, (Subdomain)subdomain, Str(Arg("Vision")), Strs(Arg("Namespaces")), at));
                break;
            case "GlossaryTerm" when Pos(0) is { } term:
                acc.Terms.Add(new(term, Pos(1) ?? "", Str(Arg("Context")), [.. self is null ? [] : new[] { self }, .. Types(Arg("Symbols"))], self, at));
                break;
            case "AcceptViolation" when ctor is [{ Kind: TypedConstantKind.Enum } c]:
                if (RuleOf(c) is { } rule) acc.Accepted.Add(new(rule, Str(Arg("Target")) ?? self ?? project, Str(Arg("Justification")), at));
                break;
            case "Layer" when self is null && Pos(0) is { } layer && ctor.Length == 2 && ctor[1].Value is int ring:
                var disabled = Arg("DisabledRules") is { Kind: TypedConstantKind.Array, IsNull: false } d ? d.Values.Select(RuleOf).OfType<Rule>().ToArray() : [];
                acc.Layers.Add(new(layer, ring, disabled, at, Strs(Arg("ForbiddenNamespaces"))));
                break;
            case "ContextRelation" when self is null && Pos(0) is { } from && Pos(1) is { } to && ctor.Length == 3 && ctor[2].Value is int pattern:
                acc.Relations.Add(new(from, to, (ContextPattern)pattern, Type(Arg("Via")), at));
                break;
            case "CompositionRoot" when self is null:
                acc.CompositionRoots.Add(at);
                break;
            case var role when self is not null && Roles.TryGetValue(role, out var kind):
                acc.Roles.Add(new(self, kind, Pos(0), Types(Arg("Members")), Strs(Arg("Invariants")), Types(Arg("Events")), Type(Arg("Repository")), at));
                break;
        }
    }

    // ponytail: multi-targeted projects load once per TFM; we keep the first.
    /// <summary>One-shot load (CLI). The MCP session keeps its workspace open instead, see <see cref="SolutionSession"/>.</summary>
    public static async Task<Facts> LoadAsync(string solutionPath, CancellationToken ct = default)
    {
        using var ws = MSBuildWorkspace.Create();
        var diags = new List<string>();
        ws.RegisterWorkspaceFailedHandler(e => diags.Add($"{e.Diagnostic.Kind}: {e.Diagnostic.Message}"));
        var sln = await ws.OpenSolutionAsync(Path.GetFullPath(solutionPath), cancellationToken: ct);
        return await FromSolutionAsync(sln, diags, ct);
    }

    public static async Task<Facts> FromSolutionAsync(Solution sln, IEnumerable<string> loadDiagnostics, CancellationToken ct = default)
    {
        var solutionPath = sln.FilePath!;
        var root = Path.GetDirectoryName(solutionPath)!;
        // ponytail: MSBuildWorkspace warns that the attributes project has no matching metadata reference although the attributes
        // resolve fine; it is tooling we skip anyway, so the warning would only make a complete load look partial.
        var diags = loadDiagnostics.Where(d => !d.Contains(AttributesProject + ".csproj")).ToList();

        string NameOf(Project p) => Path.GetFileNameWithoutExtension(p.FilePath)!;
        var projects = sln.Projects.GroupBy(p => p.FilePath).Select(g => g.First()).Where(p => NameOf(p) != AttributesProject).ToList();
        var byId = projects.ToDictionary(p => p.Id, NameOf);
        var assemblyToProject = new Dictionary<string, string>();
        var facts = new List<ProjectFact>();
        var types = new List<TypeFact>();
        var refs = new List<Ref>();
        var typeRefs = new List<TypeRef>();
        var creations = new List<Creation>();
        var compilations = new Dictionary<string, Compilation>();
        var found = new Found();

        foreach (var p in projects)
        {
            var comp = await p.GetCompilationAsync(ct);
            if (comp is null) { diags.Add($"No compilation for {NameOf(p)}"); continue; }
            compilations[NameOf(p)] = comp;
            assemblyToProject[comp.AssemblyName ?? NameOf(p)] = NameOf(p);

            // Source-generator output (e.g. [GeneratedRegex]'s file-local Utilities) is not part of the architecture and repeats per project.
            var userTrees = (await Task.WhenAll(p.Documents.Select(d => d.GetSyntaxTreeAsync(ct)))).ToHashSet();
            var named = comp.GetSymbolsWithName(_ => true, SymbolFilter.Type, ct).OfType<INamedTypeSymbol>()
                .Where(t => !t.IsImplicitlyDeclared && t.Locations.Any(l => l.IsInSource && userTrees.Contains(l.SourceTree))).ToList();
            var top = named.Where(t => t.ContainingType is null).ToList();
            facts.Add(new ProjectFact(NameOf(p),
                p.ProjectReferences.Select(r => byId.GetValueOrDefault(r.ProjectId)).OfType<string>().Distinct().ToArray(),
                top.Count,
                top.Count(t => t.TypeKind == TypeKind.Interface || t.IsAbstract),
                Path.GetRelativePath(root, Path.GetDirectoryName(p.FilePath)!).Replace('\\', '/')));
            types.AddRange(named.Select(t => BuildType(t, NameOf(p), root)));
            foreach (var a in comp.Assembly.GetAttributes()) Read(a, null, comp, NameOf(p), root, found);
            foreach (var t in named) foreach (var a in t.GetAttributes()) Read(a, t, comp, NameOf(p), root, found);
        }

        foreach (var (name, comp) in compilations)
        {
            var seen = new HashSet<(string, string, string, string)>();
            var seenTypes = new HashSet<(string, string)>();
            foreach (var tree in comp.SyntaxTrees)
            {
                var model = comp.GetSemanticModel(tree);
                var file = Path.GetRelativePath(root, tree.FilePath).Replace('\\', '/');
                string? FromType(SyntaxNode node)
                {
                    var enclosing = model.GetEnclosingSymbol(node.SpanStart);
                    var t = enclosing as INamedTypeSymbol ?? enclosing?.ContainingType;
                    return t is null ? null : Fmt(Outermost(t));
                }
                foreach (var node in (await tree.GetRootAsync(ct)).DescendantNodes())
                {
                    if (node is BaseObjectCreationExpressionSyntax
                        && model.GetSymbolInfo(node, ct).Symbol is IMethodSymbol { ContainingType: { } made }
                        && assemblyToProject.TryGetValue(made.ContainingAssembly.Name, out var madeProject)
                        && FromType(node) is { } creator)
                    {
                        creations.Add(new Creation(creator, name, Fmt(Outermost(made)), madeProject, file,
                            tree.GetLineSpan(node.Span).StartLinePosition.Line + 1));
                        continue;
                    }
                    if (node is not SimpleNameSyntax) continue;
                    if (model.GetSymbolInfo(node, ct).Symbol is not { } s
                        || s.Kind is not (SymbolKind.NamedType or SymbolKind.Method or SymbolKind.Property or SymbolKind.Field or SymbolKind.Event)
                        || s.ContainingAssembly is not { } asm) continue;
                    var line = tree.GetLineSpan(node.Span).StartLinePosition.Line + 1;
                    var fromNs = model.GetEnclosingSymbol(node.SpanStart)?.ContainingNamespace?.ToDisplayString() ?? "";
                    var toNs = s.ContainingNamespace?.ToDisplayString() ?? "";
                    if (seen.Add((fromNs, asm.Name, toNs, file)))
                        refs.Add(new Ref(name, fromNs, asm.Name, assemblyToProject.GetValueOrDefault(asm.Name), toNs, file, line));
                    if (assemblyToProject.ContainsKey(asm.Name)
                        && (s as INamedTypeSymbol ?? s.ContainingType) is { } target
                        && FromType(node) is { } from
                        && Fmt(Outermost(target)) is var to && from != to && seenTypes.Add((from, to)))
                        typeRefs.Add(new TypeRef(from, to, file, line));
                }
            }
        }
        return new Facts(solutionPath, [.. facts], [.. refs], [.. types], [.. typeRefs], [.. creations], [.. diags], found.ToAnnotations());
    }
}