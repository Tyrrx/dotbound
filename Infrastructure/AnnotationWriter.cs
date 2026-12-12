using Application;
using Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Metadata = Core.Metadata;

namespace Infrastructure;

/// <summary>Writes role, layer and [AcceptViolation] attributes into the source with Roslyn, leaving the rest of each file as it was.</summary>
public sealed class AnnotationWriter : IAnnotationWriter
{
    const string Namespace = "Architecture";
    public const string AssemblyFile = Metadata.AnnotationsFile;

    static readonly HashSet<string> RoleNames = [.. Enum.GetNames<ElementKind>()];

    public void SetRoles(Facts facts, IReadOnlyCollection<ClassificationEntry> entries)
    {
        var types = Types(facts);
        foreach (var file in entries.GroupBy(e => types[e.Symbol].File))
            Edit(Path.Combine(facts.Root, file.Key), unit => file.Aggregate(unit, (u, e) =>
            {
                var t = types[e.Symbol];
                var context = Metadata.InferContext(facts, t.Project, t.Namespace) == e.Context ? "" : $"({Literal(e.Context)})";
                return Annotate(u, e.Symbol, RoleNames.Contains, $"{e.Kind}{context}");
            }));
    }

    public void Accept(Facts facts, IReadOnlyCollection<Violation> violations)
    {
        var types = Types(facts);
        var pending = violations.DistinctBy(v => Metadata.AcceptKey(v.RuleId, v.Symbol)).ToList();
        foreach (var file in pending.Where(v => types.ContainsKey(v.Symbol)).GroupBy(v => types[v.Symbol].File))
            Edit(Path.Combine(facts.Root, file.Key), unit => file.Aggregate(unit, (u, v) => Annotate(u, v.Symbol, _ => false, $"AcceptViolation(Rule.{v.RuleId})")));

        // project-level symbols (a project, namespace or "A -> B" edge) go on the assembly of the project they belong to
        string ProjectOf(Violation v) =>
            v.Project ?? facts.Projects.Select(p => p.Name).FirstOrDefault(n => v.Symbol.StartsWith(n, StringComparison.Ordinal)) ?? facts.Projects[0].Name;
        foreach (var project in pending.Where(v => !types.ContainsKey(v.Symbol)).GroupBy(ProjectOf))
            AppendAssembly(facts, project.Key, project.Select(v => $"AcceptViolation(Rule.{v.RuleId}{(v.Symbol == project.Key ? "" : $", Target = {Literal(v.Symbol)}")})"));
    }

    public void DeclareLayers(Facts facts, IReadOnlyCollection<Layer> layers, string? compositionRoot)
    {
        var layered = facts.Annotations.Layers.Select(l => l.At.Project).ToHashSet();
        var hasRoot = facts.Annotations.CompositionRoots.Length > 0;
        foreach (var p in facts.Projects)
        {
            var attributes = new List<string>();
            if (!layered.Contains(p.Name) && layers.FirstOrDefault(l => l.Projects.Any(g => Metadata.Glob(g, p.Name))) is { } l)
            {
                var args = new List<string> { Literal(l.Name), $"{l.Ring}" };
                if (l.DisabledRules is { Length: > 0 } rules) args.Add($"DisabledRules = new[] {{ {string.Join(", ", rules.Select(r => $"Rule.{r}"))} }}");
                if (l.ForbiddenNamespaces is { Length: > 0 } ns) args.Add($"ForbiddenNamespaces = new[] {{ {string.Join(", ", ns.Select(Literal))} }}");
                attributes.Add($"Layer({string.Join(", ", args)})");
            }
            if (!hasRoot && p.Name == compositionRoot) attributes.Add("CompositionRoot");
            if (attributes.Count > 0) AppendAssembly(facts, p.Name, attributes);
        }
    }

    /// <summary>Appends <c>[assembly: …]</c> lists to the project's <see cref="AssemblyFile"/>, creating it when missing.</summary>
    static void AppendAssembly(Facts facts, string project, IEnumerable<string> attributes)
    {
        var path = Path.Combine(facts.Root, facts.Projects.First(p => p.Name == project).Dir, AssemblyFile);
        if (!File.Exists(path)) File.WriteAllText(path, "");
        Edit(path, unit =>
        {
            var eol = Eol(unit);
            return AddUsing(unit.AddAttributeLists([.. attributes.Select(a => Parse($"assembly: {a}").WithTrailingTrivia(SyntaxFactory.EndOfLine(eol)))]), eol);
        });
    }

    public void Remove(Facts facts, IReadOnlyCollection<AcceptDecl> accepts)
    {
        foreach (var file in accepts.GroupBy(a => a.At.File))
        {
            var path = Path.Combine(facts.Root, file.Key);
            Edit(path, unit =>
            {
                bool Doomed(AttributeSyntax a) => ShortName(a.Name) == "AcceptViolation"
                    && file.Any(x => x.At.Line == a.GetLocation().GetLineSpan().StartLinePosition.Line + 1
                                     && a.ArgumentList?.Arguments.FirstOrDefault()?.Expression is MemberAccessExpressionSyntax r && r.Name.Identifier.ValueText == x.RuleId.ToString());
                var eol = Eol(unit);
                unit = unit.ReplaceNodes(unit.DescendantNodes().OfType<AttributeSyntax>().Where(Doomed), (_, a) => a.WithAdditionalAnnotations(Drop));
                // one owner at a time: a type declaration is rebuilt as a whole, an assembly-level list is trimmed or dropped
                while (unit.DescendantNodes().OfType<AttributeSyntax>().FirstOrDefault(a => a.HasAnnotation(Drop)) is { Parent: AttributeListSyntax list })
                    unit = list.Parent switch
                    {
                        MemberDeclarationSyntax decl => unit.ReplaceNode(decl, Rebuild(decl, a => !a.HasAnnotation(Drop), null, eol)),
                        _ when list.Attributes.All(a => a.HasAnnotation(Drop)) => unit.RemoveNode(list, SyntaxRemoveOptions.KeepNoTrivia)!,
                        _ => unit.ReplaceNode(list, list.WithAttributes(SyntaxFactory.SeparatedList(list.Attributes.Where(a => !a.HasAnnotation(Drop))))),
                    };
                return unit;
            });
            // a generated file left without attributes or code has no purpose
            if (Path.GetFileName(path) == AssemblyFile && CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot() is CompilationUnitSyntax { AttributeLists.Count: 0, Members.Count: 0 })
                File.Delete(path);
        }
    }

    static readonly SyntaxAnnotation Drop = new();

    static Dictionary<string, TypeFact> Types(Facts f) => f.Types.DistinctBy(t => t.Fqn).ToDictionary(t => t.Fqn);

    static void Edit(string path, Func<CompilationUnitSyntax, CompilationUnitSyntax> change)
    {
        var text = File.ReadAllText(path);
        var unit = (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(text, path: path).GetRoot();
        var result = change(unit).ToFullString();
        if (result != text) File.WriteAllText(path, result);
    }

    /// <summary>Adds <paramref name="attribute"/> to the declaration of <paramref name="fqn"/>, first removing the attributes whose
    /// short name <paramref name="replaces"/> matches.</summary>
    // ponytail: edits the declaration in the type's first source file only; another partial part with a role attribute is not touched.
    static CompilationUnitSyntax Annotate(CompilationUnitSyntax unit, string fqn, Func<string, bool> replaces, string attribute)
    {
        var decl = unit.DescendantNodes().OfType<MemberDeclarationSyntax>()
                       .FirstOrDefault(d => d is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax && FullName(d) == fqn)
                   ?? throw new UseCaseException($"No declaration of {fqn} found in its source file.");
        var eol = Eol(unit);
        return AddUsing(unit.ReplaceNode(decl, Rebuild(decl, a => !replaces(ShortName(a.Name)), Parse(attribute), eol)), eol);
    }

    /// <summary>The declaration with only the attributes <paramref name="keep"/> accepts, plus <paramref name="add"/>.
    /// Each attribute list ends up on its own line, indented like the declaration; comments above it stay above it.</summary>
    static MemberDeclarationSyntax Rebuild(MemberDeclarationSyntax decl, Func<AttributeSyntax, bool> keep, AttributeListSyntax? add, string eol)
    {
        var lead = decl.GetLeadingTrivia();
        var indent = SyntaxFactory.TriviaList(lead.Reverse().TakeWhile(t => t.IsKind(SyntaxKind.WhitespaceTrivia)).Reverse());
        var lists = decl.AttributeLists
            .Select(l => l.Attributes.All(keep) ? l : l.WithAttributes(SyntaxFactory.SeparatedList(l.Attributes.Where(keep))))
            .Where(l => l.Attributes.Count > 0)
            .Select(l => l.WithoutTrivia())
            .Concat(add is null ? [] : [add])
            .Select((l, i) => l.WithLeadingTrivia(i == 0 ? lead : indent).WithTrailingTrivia(SyntaxFactory.EndOfLine(eol)))
            .ToList();
        return decl.WithAttributeLists(default).WithLeadingTrivia(lists.Count == 0 ? lead : indent).WithAttributeLists(SyntaxFactory.List(lists));
    }

    static string FullName(SyntaxNode decl)
    {
        var parts = new List<string>();
        for (var n = decl; n is not null; n = n.Parent)
            switch (n)
            {
                case BaseTypeDeclarationSyntax t: parts.Add(t.Identifier.Text); break;
                case DelegateDeclarationSyntax d: parts.Add(d.Identifier.Text); break;
                case BaseNamespaceDeclarationSyntax ns: parts.Add(ns.Name.ToString()); break;
            }
        parts.Reverse();
        return string.Join(".", parts);
    }

    static string ShortName(NameSyntax name)
    {
        var s = name switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.Text,
            AliasQualifiedNameSyntax a => a.Name.Identifier.Text,
            SimpleNameSyntax n => n.Identifier.Text,
            _ => name.ToString(),
        };
        return s.EndsWith("Attribute") ? s[..^"Attribute".Length] : s;
    }

    /// <summary>One attribute list from its text, e.g. <c>ValueObject</c> or <c>assembly: AcceptViolation(Rule.UnstableDependency)</c>.</summary>
    static AttributeListSyntax Parse(string attribute) =>
        SyntaxFactory.ParseCompilationUnit($"[{attribute}]" + (attribute.StartsWith("assembly:") ? "" : " class X {}"))
            .DescendantNodes().OfType<AttributeListSyntax>().First().WithoutTrivia();

    static CompilationUnitSyntax AddUsing(CompilationUnitSyntax unit, string eol) =>
        unit.Usings.Any(u => u.Name?.ToString() == Namespace) ? unit
            : unit.AddUsings(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(Namespace)).NormalizeWhitespace().WithTrailingTrivia(SyntaxFactory.EndOfLine(eol)));

    static string Eol(SyntaxNode node) =>
        node.DescendantTrivia().FirstOrDefault(t => t.IsKind(SyntaxKind.EndOfLineTrivia)) is { RawKind: not 0 } t ? t.ToString() : "\n";

    static string Literal(string s) => SymbolDisplay.FormatLiteral(s, quote: true);
}
