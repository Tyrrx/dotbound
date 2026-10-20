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
        var diags = loadDiagnostics.ToList();

        var projects = sln.Projects.GroupBy(p => p.FilePath).Select(g => g.First()).ToList();
        string NameOf(Project p) => Path.GetFileNameWithoutExtension(p.FilePath)!;
        var byId = projects.ToDictionary(p => p.Id, NameOf);
        var assemblyToProject = new Dictionary<string, string>();
        var facts = new List<ProjectFact>();
        var types = new List<TypeFact>();
        var refs = new List<Ref>();
        var typeRefs = new List<TypeRef>();
        var creations = new List<Creation>();
        var compilations = new Dictionary<string, Compilation>();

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
                top.Count(t => t.TypeKind == TypeKind.Interface || t.IsAbstract)));
            types.AddRange(named.Select(t => BuildType(t, NameOf(p), root)));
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
        return new Facts(solutionPath, [.. facts], [.. refs], [.. types], [.. typeRefs], [.. creations], [.. diags]);
    }
}