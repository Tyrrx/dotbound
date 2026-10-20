using Core;
using Xunit;

namespace Tests;

public class RuleTests
{
    static readonly string[] ShopRules = ["CA001", "CA002", "CA003"];
    static readonly string[] DdRules =
        ["CA001", "CA002", "CA005", "CA006", "DDD001", "DDD002", "DDD003", "DDD004", "DDD005", "DDD006", "DDD007", "DDD008", "META001", "META002"];

    public static TheoryData<string> Shop() => new(ShopRules);
    public static TheoryData<string> Dd() => new(DdRules);

    [Theory, MemberData(nameof(Shop))]
    public async Task Shop_fixture_fires(string id)
    {
        var (f, m) = await Fixture.Load("Shop");
        Assert.Contains(Rules.Check(f, m), v => v.RuleId == id);
    }

    [Theory, MemberData(nameof(Dd))]
    public async Task Dd_fixture_fires(string id)
    {
        var (f, m) = await Fixture.Load("Dd");
        var hit = Rules.Check(f, m).Where(v => v.RuleId == id).ToList();
        Assert.NotEmpty(hit);
        Assert.All(hit, v => Assert.False(string.IsNullOrWhiteSpace(v.FixHint)));
    }

    [Fact]
    public void CA004_flags_dependency_on_a_less_stable_project()
    {
        // X -> A -> B -> {C, D}: I(A)=0.5 but I(B)=0.67
        ProjectFact P(string n, params string[] refs) => new(n, refs, 1, 0);
        var f = new Facts("/x/s.slnx", [P("X", "A"), P("A", "B"), P("B", "C", "D"), P("C"), P("D")], [], [], [], [], [], Annotations.None);
        var v = Assert.Single(Rules.Check(f, new ArchitectureConfig(1, "", null, [], [], []), ["CA004"]));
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
            ], [], [], []);
        var f = new Facts("/x/s.slnx", [], [], [T("App.Sales.Order", "P"), T("Q.Invoice", "Q"), T("App.Sales.Refund", "P"), T("R.Loose", "R"), T("R.Lost", "R")],
            [], [], [], notes);
        var m = Metadata.Materialize(f, new ArchitectureConfig(1, "", null, [], [], []));
        string[] In(string c) => [.. m.Contexts.Single(x => x.Name == c).Elements.Select(e => e.Symbol)];
        Assert.Equal(["App.Sales.Order"], In("Sales"));
        Assert.Equal(["Q.Invoice", "App.Sales.Refund"], In("Billing"));
        Assert.Equal(["R.Loose", "R.Lost"], m.Problems!.Select(p => p.Symbol));
        Assert.All(m.Problems!, p => Assert.Equal("META001", p.RuleId));
    }

    [Fact]
    public void Every_catalogue_rule_has_a_test()
    {
        var covered = ShopRules.Concat(DdRules).Append("CA004").Append("META003").Append("ARCH001").ToHashSet();   // CA004 synthetic, META003 in SyncTests, ARCH001 in ToolTests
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
        Assert.Contains(s.FailedRows, r => r.StartsWith("CA001"));
    }

    [Fact]
    public async Task Layer_disabled_rules_exempt_only_that_layer()
    {
        var (f, m) = await Fixture.Load("Dd");
        var hit = Rules.Check(f, m, ["CA006"]);
        var layer = Metadata.LayerOf(m.Config, hit.First().Project!)!;
        var exempt = m with { Config = m.Config with { Layers = [.. m.Config.Layers.Select(l => l.Name == layer.Name ? l with { DisabledRules = ["CA006"] } : l)] } };
        var left = Rules.Check(f, exempt, ["CA006"]);
        Assert.DoesNotContain(left, v => Metadata.LayerOf(m.Config, v.Project!)?.Name == layer.Name);
        Assert.Equal(hit.Count(v => Metadata.LayerOf(m.Config, v.Project!)?.Name != layer.Name), left.Count);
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
        Assert.DoesNotContain(Rules.Check(f, declared), v => v.RuleId == "DDD008");
        var acl = declared with { Contexts = [.. m.Contexts.Select(c => c.Name == "Ordering" ? With(c, new("Billing", ContextPattern.AntiCorruptionLayer, "Dd.Application.PlaceOrderHandler")) : c)] };
        Assert.Contains(Rules.Check(f, acl), v => v.RuleId == "DDD008" && v.Message.Contains("directly instead of through"));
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