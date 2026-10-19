using System.Text.Json;
using ModelContextProtocol;
using Spectre.Console.Cli;
using Xunit;

public class ToolTests
{
    static async Task<(ArchTools Tools, string Root)> Open(string fixture, bool metadata = true)
    {
        var sln = Fixture.Copy(fixture, metadata);
        var tools = new ArchTools(new SolutionSession());
        await tools.LoadSolution(sln, TestContext.Current.CancellationToken);
        return (tools, Path.GetDirectoryName(sln)!);
    }

    [Fact]
    public async Task Tools_fail_clearly_before_load()
    {
        var e = await Assert.ThrowsAsync<McpException>(() => Task.FromResult(new ArchTools(new SolutionSession()).CheckArchitecture()));
        Assert.Contains("load_solution", e.Message);
    }

    [Fact]
    public async Task Init_scaffolds_once_and_never_overwrites()
    {
        var (t, root) = await Open("Clean", metadata: false);
        Assert.Contains("Created", t.InitMetadata());
        var cfg = Metadata.Load(root)!;
        Assert.Equal("Clean.Api", cfg.CompositionRoot);
        File.WriteAllText(Metadata.ConfigPath(root), File.ReadAllText(Metadata.ConfigPath(root)) + " ");
        Assert.Contains("already exists", t.InitMetadata());
        Assert.EndsWith(" ", File.ReadAllText(Metadata.ConfigPath(root)));
    }

    [Fact]
    public async Task Classification_flow_suggest_then_set_then_check()
    {
        var (t, root) = await Open("Clean", metadata: false);
        t.InitMetadata();
        var suggestions = t.SuggestClassification();
        ElementKind? KindOf(string s) => suggestions.FirstOrDefault(x => x.Symbol == s)?.Kind;
        Assert.Equal(ElementKind.AggregateRoot, KindOf("Clean.Domain.Ordering.Order"));
        Assert.Equal(ElementKind.Repository, KindOf("Clean.Domain.Ordering.IOrderRepository"));
        Assert.Equal(ElementKind.ValueObject, KindOf("Clean.Domain.Ordering.Money"));
        Assert.Equal(ElementKind.DomainEvent, KindOf("Clean.Domain.Ordering.OrderPlaced"));
        Assert.Equal(ElementKind.UseCase, KindOf("Clean.Application.PlaceOrderHandler"));
        Assert.Equal(ElementKind.Dto, KindOf("Clean.Application.PlaceOrderRequest"));
        Assert.Equal(ElementKind.Repository, KindOf("Clean.Infrastructure.SqlOrderRepository"));   // implementations are repositories too; DDD006 checks where they live

        t.UpsertContext(new("Ordering", Subdomain.Core, null, ["Clean.Domain.Ordering*"], [], [], [], []));
        t.SetClassification([.. suggestions.Select(s => new ClassificationEntry(s.Symbol, "Ordering", s.Kind!.Value))]);
        Assert.Empty(t.SuggestClassification());
        Assert.Equal(7, Metadata.LoadContexts(root).Single().Elements.Length);
        Assert.Equal(0, t.CheckArchitecture().Violations.Count(v => v.Severity == Severity.Error));
    }

    [Fact]
    public async Task Set_classification_moves_a_type_between_contexts()
    {
        var (t, root) = await Open("Clean");
        t.UpsertContext(new("Billing", Subdomain.Supporting, null, [], [], [], [], []));
        t.SetClassification([new("Clean.Domain.Ordering.Money", "Billing", ElementKind.ValueObject)]);
        var contexts = Metadata.LoadContexts(root).ToDictionary(c => c.Name);
        Assert.DoesNotContain(contexts["Ordering"].Elements, e => e.Symbol.EndsWith(".Money"));
        Assert.Contains(contexts["Billing"].Elements, e => e.Symbol.EndsWith(".Money"));
    }

    [Fact]
    public async Task Aggregate_parts_cannot_be_reclassified_by_set_classification()
    {
        var (t, _) = await Open("Clean");
        var e = Assert.Throws<McpException>(() => t.SetClassification([new("Clean.Domain.Ordering.Order", "Ordering", ElementKind.ValueObject)]));
        Assert.Contains("upsert_context", e.Message);
    }

    [Fact]
    public async Task Invalid_input_is_rejected_without_writing()
    {
        var (t, root) = await Open("Clean");
        var before = Directory.EnumerateFiles(Path.Combine(root, Metadata.Dir), "*", SearchOption.AllDirectories).Count();
        Assert.Contains("do not resolve", Assert.Throws<McpException>(() =>
            t.UpsertContext(new("Ghost", Subdomain.Core, null, [], [], [new("No.Such.Type", ElementKind.Entity)], [], []))).Message);
        Assert.Throws<McpException>(() => t.UpsertContext(new("../evil", Subdomain.Core, null, [], [], [], [], [])));
        Assert.Throws<McpException>(() => t.SetClassification([new("Clean.Domain.Ordering.Order", "Nope", ElementKind.Entity)]));
        Assert.Throws<McpException>(() => t.SetClassification([new("No.Such.Type", "Ordering", ElementKind.Entity)]));
        Assert.Throws<McpException>(() => t.RecordDecision("t", "maybe", "c", "d", "q"));
        Assert.Equal(before, Directory.EnumerateFiles(Path.Combine(root, Metadata.Dir), "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public async Task Decisions_are_numbered_and_slugged()
    {
        var (t, root) = await Open("Clean");
        var first = t.RecordDecision("Use outbox for events!", "accepted", "ctx", "decision", "conseq", ["direct publish"]);
        var second = t.RecordDecision("Second", "proposed", "ctx", "decision", "conseq");
        Assert.Equal((1, 2), (first.Id, second.Id));
        Assert.True(File.Exists(Path.Combine(root, Metadata.Dir, "decisions", "0001-use-outbox-for-events.json")));
        Assert.Equal(2, ((Adr[])t.GetMetadata("decisions")).Length);
    }

    [Fact]
    public async Task Baseline_hides_known_violations_and_new_ones_still_fail()
    {
        var (t, root) = await Open("Dd");
        var total = t.CheckArchitecture().Count;
        Assert.True(total > 0);
        t.BaselineViolations();
        var after = t.CheckArchitecture();
        Assert.Equal((0, total), (after.Count, after.Baselined));
        Assert.Equal(total, t.CheckArchitecture(includeBaselined: true).Count);

        // a violation created after baselining is not covered by it
        var ordering = Metadata.LoadContexts(root).Single(c => c.Name == "Ordering");
        t.UpsertContext(ordering with { Elements = [.. ordering.Elements, new("Dd.Domain.Ordering.Stray", ElementKind.ValueObject)] });
        Assert.Contains(t.CheckArchitecture().Violations, v => v.RuleId == "DDD003" && v.Symbol == "Dd.Domain.Ordering.Stray");
    }

    [Fact]
    public async Task Partial_baseline_keeps_other_rules()
    {
        var (t, root) = await Open("Dd");
        t.BaselineViolations(["CA001"]);
        t.BaselineViolations(["CA002"]);
        var kept = Metadata.LoadBaseline(root);
        Assert.Contains(kept, x => x.StartsWith("CA001|"));
        Assert.Contains(kept, x => x.StartsWith("CA002|"));
        Assert.DoesNotContain(t.CheckArchitecture().Violations, v => v.RuleId is "CA001" or "CA002");
    }

    [Fact]
    public async Task Simulate_reports_resolved_violations_without_touching_disk()
    {
        var (t, root) = await Open("Dd");
        var ordering = Metadata.LoadContexts(root).Single(c => c.Name == "Ordering");
        var snapshot = File.ReadAllText(Path.Combine(root, Metadata.Dir, "contexts", "Ordering.json"));
        var result = t.SimulateChange(new(null, [ordering with { Relations = [new("Billing", ContextPattern.CustomerSupplier, null)] }], null));
        Assert.Contains(result.Resolved, v => v.RuleId == "DDD008");
        Assert.Empty(result.Introduced);
        Assert.True(result.After.DomainDrivenDesign >= result.Before.DomainDrivenDesign);
        Assert.Equal(snapshot, File.ReadAllText(Path.Combine(root, Metadata.Dir, "contexts", "Ordering.json")));
    }

    [Fact]
    public async Task Simulate_can_introduce_violations()
    {
        var (t, _) = await Open("Clean");
        // calling the use case a domain event makes DDD004 fire (not named in past tense)
        var result = t.SimulateChange(new(null, null, [new("Clean.Application.PlaceOrderHandler", "Ordering", ElementKind.DomainEvent)]));
        Assert.Contains(result.Introduced, v => v.RuleId == "DDD004");
    }

    [Fact]
    public async Task Dependency_graph_and_describe_types()
    {
        var (t, _) = await Open("Clean");
        var g = t.GetDependencyGraph();
        Assert.Contains(g.Edges, e => e is { From: "Clean.Application", To: "Clean.Domain" });
        Assert.Equal(0, g.Nodes.Single(n => n.Name == "Clean.Domain").Instability);
        Assert.Empty(g.Cycles);
        var d = t.DescribeTypes("Clean.Domain");
        var order = d.Items.Single(i => i.Fqn == "Clean.Domain.Ordering.Order");
        Assert.True(order.HasId);
        Assert.Equal(ElementKind.AggregateRoot, order.Classification);
        Assert.Equal("Ordering", order.Context);
        Assert.Equal("Domain", order.Layer);
        Assert.Single(t.DescribeTypes("Clean.*", page: 0, pageSize: 1).Items);
    }

    [Fact]
    public void Resources_describe_rules_and_schemas()
    {
        Assert.All(Rules.Catalogue, r => Assert.Contains(r.Id, ArchResources.Rules()));
        using var schema = JsonDocument.Parse(ArchResources.Schema());
        Assert.Equal(4, schema.RootElement.EnumerateObject().Count());
        Assert.Contains("ForbiddenNamespaces", ArchResources.Schema(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cli_exit_codes()
    {
        Assert.Equal(1, await Cli.Create().RunAsync(["check", Fixture.Sln("Dd")], TestContext.Current.CancellationToken));
        Assert.Equal(0, await Cli.Create().RunAsync(["check", Fixture.Sln("Clean")], TestContext.Current.CancellationToken));
        Assert.Equal(2, await Cli.Create().RunAsync(["check", Fixture.Copy("Clean", withMetadata: false)], TestContext.Current.CancellationToken));
        // only warnings/info remain once errors are baselined away; --fail-on picks the threshold
        Assert.Equal(1, await Cli.Create().RunAsync(["check", Fixture.Sln("Dd"), "--fail-on", "info"], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cli_respects_baseline()
    {
        var sln = Fixture.Copy("Dd");
        var tools = new ArchTools(new SolutionSession());
        await tools.LoadSolution(sln, TestContext.Current.CancellationToken);
        tools.BaselineViolations();
        Assert.Equal(0, await Cli.Create().RunAsync(["check", sln, "--fail-on", "info"], TestContext.Current.CancellationToken));
        Assert.Equal(1, await Cli.Create().RunAsync(["check", sln, "--include-baselined"], TestContext.Current.CancellationToken));
    }
}
