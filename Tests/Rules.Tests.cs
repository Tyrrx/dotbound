using Core;
using Xunit;

namespace Tests;

public class RuleTests
{
    static readonly Rule[] ShopRules = [Rule.DependencyPointsOutward, Rule.FrameworkInInnerLayer, Rule.DependencyCycle];
    static readonly Rule[] DdRules =
        [Rule.DependencyPointsOutward, Rule.FrameworkInInnerLayer, Rule.UseCaseLeaksFrameworkType, Rule.NewOutsideCompositionRoot, Rule.AggregateHeldByReference, Rule.AnemicEntity, Rule.ValueObjectWithoutValueSemantics, Rule.DomainEventNotAFact, Rule.RepositoryForNonRoot, Rule.RepositoryMisplaced, Rule.TechnicalNameInDomain, Rule.UndeclaredContextDependency, Rule.ModelUnknownReference, Rule.ModelUnclassifiedType];

    public static TheoryData<Rule> Shop() => new(ShopRules);
    public static TheoryData<Rule> Dd() => new(DdRules);

    [Theory, MemberData(nameof(Shop))]
    public async Task Shop_fixture_fires(Rule id)
    {
        var (f, m) = await Fixture.Load("Shop");
        Assert.Contains(Rules.Check(f, m), v => v.RuleId == id);
    }

    [Theory, MemberData(nameof(Dd))]
    public async Task Dd_fixture_fires(Rule id)
    {
        var (f, m) = await Fixture.Load("Dd");
        var hit = Rules.Check(f, m).Where(v => v.RuleId == id).ToList();
        Assert.NotEmpty(hit);
        Assert.All(hit, v => Assert.False(string.IsNullOrWhiteSpace(v.FixHint)));
    }

    [Fact]
    public void UnstableDependency_flags_dependency_on_a_less_stable_project()
    {
        // X -> A -> B -> {C, D}: I(A)=0.5 but I(B)=0.67
        ProjectFact P(string n, params string[] refs) => new(n, refs, 1, 0);
        var f = new Facts("/x/s.slnx", [P("X", "A"), P("A", "B"), P("B", "C", "D"), P("C"), P("D")], [], [], [], [], [], Annotations.None);
        var v = Assert.Single(Rules.Check(f, ArchitectureConfig.None, [Rule.UnstableDependency]));
        Assert.Equal("A -> B", v.Symbol);
    }

    [Fact]
    public void Materialize_places_types_by_name_namespace_or_sole_context()
    {
        TypeFact T(string fqn, string project) => new(fqn, fqn[(fqn.LastIndexOf('.') + 1)..], fqn[..fqn.LastIndexOf('.')], project, "class",
            true, false, false, false, false, false, [], 0, 0, false, false, [], [], "x.cs", 1);
        Site At(string project) => new(project, "x.cs", 1);
        RoleDecl Role(string type, string project, string? context = null) => new(type, ElementKind.Entity, context, [], [], [], null, At(project));
        var notes = new Annotations(
            [new("Sales", Subdomain.Core, null, ["App.Sales*"], At("P")), new("Billing", Subdomain.Supporting, null, [], At("Q"))],
            [
                Role("App.Sales.Order", "P"),                    // namespace glob
                Role("Q.Invoice", "Q"),                          // the only context its project declares
                Role("App.Sales.Refund", "P", "Billing"),        // named explicitly, wins over the namespace
                Role("R.Loose", "R"),                            // nothing to infer from
                Role("R.Lost", "R", "Shipping"),                 // names an undeclared context
            ], [], [], [], [], [], []);
        var f = new Facts("/x/s.slnx", [], [], [T("App.Sales.Order", "P"), T("Q.Invoice", "Q"), T("App.Sales.Refund", "P"), T("R.Loose", "R"), T("R.Lost", "R")],
            [], [], [], notes);
        var m = Metadata.Materialize(f, ArchitectureConfig.None);
        string[] In(string c) => [.. m.Contexts.Single(x => x.Name == c).Elements.Select(e => e.Symbol)];
        Assert.Equal(["App.Sales.Order"], In("Sales"));
        Assert.Equal(["Q.Invoice", "App.Sales.Refund"], In("Billing"));
        Assert.Equal(["R.Loose", "R.Lost"], m.Problems!.Select(p => p.Symbol));
        Assert.All(m.Problems!, p => Assert.Equal(Rule.ModelUnknownReference, p.RuleId));
    }

    [Fact]
    public void Every_catalogue_rule_has_a_test()
    {
        var covered = ShopRules.Concat(DdRules).Append(Rule.UnstableDependency).Append(Rule.ModelUnlayeredProject).Append(Rule.StaleAccept).ToHashSet();   // UnstableDependency synthetic, ModelUnlayeredProject in SyncTests, StaleAccept in ToolTests
        Assert.Equal(Rules.Catalogue.Select(r => r.Id).Order(), covered.Order());
    }

    [Fact]
    public async Task Clean_fixture_has_no_violations_and_top_scores()
    {
        var (f, m) = await Fixture.Load("Clean");
        Assert.Empty(Rules.Check(f, m));
        var s = Checker.Run(f, m, []).Scores;
        Assert.Equal((10, 10), (s.CleanArchitecture, s.DomainDrivenDesign));
        Assert.Empty(s.FailedRows);
    }

    [Fact]
    public async Task Dd_scores_are_low_and_explain_themselves()
    {
        var (f, m) = await Fixture.Load("Dd");
        var s = Checker.Run(f, m, []).Scores;
        Assert.InRange(s.CleanArchitecture, 0, 5);
        Assert.InRange(s.DomainDrivenDesign, 0, 5);
        Assert.Contains(s.FailedRows, r => r.StartsWith(Rule.DependencyPointsOutward.ToString()));
    }

    [Fact]
    public async Task Layer_disabled_rules_exempt_only_that_layer()
    {
        var (f, m) = await Fixture.Load("Dd");
        var hit = Rules.Check(f, m, [Rule.NewOutsideCompositionRoot]);
        var layer = Metadata.LayerOf(m, hit.First().Project!)!;
        var exempt = m with { Layers = [.. m.Layers.Select(l => l.Name == layer.Name ? l with { DisabledRules = [Rule.NewOutsideCompositionRoot] } : l)] };
        var left = Rules.Check(f, exempt, [Rule.NewOutsideCompositionRoot]);
        Assert.DoesNotContain(left, v => Metadata.LayerOf(m, v.Project!)?.Name == layer.Name);
        Assert.Equal(hit.Count(v => Metadata.LayerOf(m, v.Project!)?.Name != layer.Name), left.Count);
    }

    [Fact]
    public void Layers_declared_inconsistently_are_drift()
    {
        Site At(string project) => new(project, project + "/ArchitectureAnnotations.cs", 2);
        var notes = Annotations.None with
        {
            Layers =
            [
                new("Domain", 0, [], At("A"), ["X*", "Y*"]), new("Domain", 1, [], At("B"), ["X*", "Y*"]), new("Domain", 0, [], At("C"), ["X*"]),
                new("Domain", 0, [], At("D"), ["Y*", "X*"]), new("Tests", 3, [Rule.ModelUnclassifiedType], At("T")),
            ],
        };
        var f = new Facts("/x/s.slnx", [new("A", [], 0, 0, "A"), new("B", [], 0, 0, "B"), new("C", [], 0, 0, "C"), new("D", [], 0, 0, "D"), new("T", [], 0, 0, "T")],
            [], [], [], [], [], notes);
        var m = Metadata.Materialize(f, ArchitectureConfig.None);
        Assert.Equal(["A", "B", "C", "D"], m.Layers.Single(l => l.Name == "Domain").Projects);
        Assert.Equal(["X*", "Y*"], m.Layers.Single(l => l.Name == "Domain").ForbiddenNamespaces!);
        // a ring and forbidden namespaces that differ from the first declaration (order does not matter), a disabled drift rule
        Assert.Equal([("B/ArchitectureAnnotations.cs", "Domain"), ("C/ArchitectureAnnotations.cs", "Domain"), ("T/ArchitectureAnnotations.cs", "Tests")],
            Rules.Drift(f, m).Select(v => (v.File!, v.Symbol)).Order());
    }

    [Fact]
    public async Task Disabled_rules_produce_nothing()
    {
        var (f, m) = await Fixture.Load("Shop");
        Assert.Empty(Rules.Check(f, m with { Config = m.Config with { DisabledRules = ShopRules } }));
    }

    [Fact]
    public async Task Relation_with_acl_silences_ddd008_but_direct_use_bypasses_it()
    {
        var (f, m) = await Fixture.Load("Dd");
        BoundedContext With(BoundedContext c, Relation r) => c with { Relations = [r] };
        var declared = m with { Contexts = [.. m.Contexts.Select(c => c.Name == "Ordering" ? With(c, new("Billing", ContextPattern.CustomerSupplier, null)) : c)] };
        Assert.DoesNotContain(Rules.Check(f, declared), v => v.RuleId == Rule.UndeclaredContextDependency);
        var acl = declared with { Contexts = [.. m.Contexts.Select(c => c.Name == "Ordering" ? With(c, new("Billing", ContextPattern.AntiCorruptionLayer, "Dd.Application.PlaceOrderHandler")) : c)] };
        Assert.Contains(Rules.Check(f, acl), v => v.RuleId == Rule.UndeclaredContextDependency && v.Message.Contains("directly instead of through"));
    }

    [Theory]
    [InlineData("OrderPlaced", true)]
    [InlineData("PaymentReceivedEvent", true)]
    [InlineData("InvoiceSent", true)]
    [InlineData("OrderPlacing", false)]
    [InlineData("PlaceOrder", false)]
    public void Past_tense(string name, bool expected) => Assert.Equal(expected, Naming.IsPastTense(name));

    [Theory]
    [InlineData("OrderManager", true)]
    [InlineData("StringUtils", true)]
    [InlineData("DataProcessor", true)]
    [InlineData("Database", false)]
    [InlineData("Order", false)]
    public void Vague_names(string name, bool expected) => Assert.Equal(expected, Naming.IsVague(name));
}