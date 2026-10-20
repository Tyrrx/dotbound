using System.Text.Json;
using Core;
using Infrastructure;
using Mcp;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Tests;

public class ToolTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<(ArchTools Tools, string Root)> Open(string fixture, bool metadata = true)
    {
        var sln = Fixture.Copy(fixture, metadata);
        var tools = new ArchTools(new SolutionSession());
        await tools.LoadSolution(sln, Ct);
        return (tools, Path.GetDirectoryName(sln)!);
    }

    /// <summary>The Dd fixture ships with drift on purpose; tests that need the model-based tools repair it first.</summary>
    internal static async Task Repair(ArchTools t, string root)
    {
        await t.UpsertContext(new("Billing", Remove: ["Dd.Domain.Billing.Gone"]), Ct);
        var status = await t.SetClassification(
            [new("Dd.Domain.Ordering.OrderManager", "Ordering", ElementKind.DomainService), new("Dd.Domain.Ordering.Stray", "Ordering", ElementKind.DomainService)], Ct);
        Assert.Contains("Model in sync", status);
    }

    [Fact]
    public async Task Tools_fail_clearly_before_load()
    {
        var e = await Assert.ThrowsAsync<McpException>(() => new ArchTools(new SolutionSession()).CheckArchitecture(ct: Ct));
        Assert.Contains("load_solution", e.Message);
    }

    [Fact]
    public async Task Unexpected_tool_errors_reach_the_client_with_their_message()
    {
        // the real server over stdio: the SDK alone would answer a non-McpException with a bare "An error occurred."
        var stderr = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var transport = new StdioClientTransport(new()
        {
            Command = "dotnet", Arguments = [typeof(ArchTools).Assembly.Location], StandardErrorLines = stderr.Enqueue,
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: Ct);
        var result = await client.CallToolAsync("load_solution", new Dictionary<string, object?> { ["path"] = "/nonexistent/x.slnx" }, cancellationToken: Ct);
        Assert.True(result.IsError);
        Assert.Contains("x.slnx", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.Contains(stderr, l => l.Contains("Tool load_solution failed"));
    }

    [Fact]
    public async Task Check_defaults_to_counts_and_lists_violations_on_request()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        var summary = await t.CheckArchitecture(ct: Ct);
        Assert.Empty(summary.Violations);
        Assert.Equal(summary.Count, summary.Groups.Sum(g => g.Count));
        var ca006 = await t.CheckArchitecture(["CA006"], details: true, ct: Ct);
        Assert.Equal(summary.Groups.Where(g => g.RuleId == "CA006").Sum(g => g.Count), ca006.Violations.Length);
    }

    [Fact]
    public async Task Set_config_rejects_unknown_or_drift_rules_per_layer()
    {
        var (t, root) = await Open("Clean");
        var cfg = ModelStore.Load(root)!;
        Layer[] With(string rule) => [.. cfg.Layers.Select((l, i) => i == 0 ? l with { DisabledRules = [rule] } : l)];
        Assert.Contains("CA06", (await Assert.ThrowsAsync<McpException>(() => t.SetConfig(cfg with { Layers = With("CA06") }, Ct))).Message);
        await Assert.ThrowsAsync<McpException>(() => t.SetConfig(cfg with { Layers = With("META002") }, Ct));
        await t.SetConfig(cfg with { Layers = With("CA006") }, Ct);
        Assert.Equal(["CA006"], ModelStore.Load(root)!.Layers[0].DisabledRules!);
    }

    [Fact]
    public async Task Init_scaffolds_once_and_never_overwrites()
    {
        var (t, root) = await Open("Clean", metadata: false);
        Assert.Contains("Created", await t.InitMetadata(Ct));
        Assert.Equal("Clean.Api", ModelStore.Load(root)!.CompositionRoot);
        Assert.Equal(["CA006"], ModelStore.Load(root)!.Layers.Single(l => l.Name == "Tests").DisabledRules!);
        File.WriteAllText(ModelStore.ConfigPath(root), File.ReadAllText(ModelStore.ConfigPath(root)) + " ");
        Assert.Contains("already exists", await t.InitMetadata(Ct));
        Assert.EndsWith(" ", File.ReadAllText(ModelStore.ConfigPath(root)));
    }

    [Fact]
    public async Task Classification_flow_suggest_then_set_then_check()
    {
        var (t, root) = await Open("Clean", metadata: false);
        await t.InitMetadata(Ct);
        var suggestions = await t.SuggestClassification(ct: Ct);
        ElementKind? KindOf(string s) => suggestions.FirstOrDefault(x => x.Symbol == s)?.Kind;
        Assert.Equal(ElementKind.AggregateRoot, KindOf("Clean.Domain.Ordering.Order"));
        Assert.Equal(ElementKind.Repository, KindOf("Clean.Domain.Ordering.IOrderRepository"));
        Assert.Equal(ElementKind.ValueObject, KindOf("Clean.Domain.Ordering.Money"));
        Assert.Equal(ElementKind.DomainEvent, KindOf("Clean.Domain.Ordering.OrderPlaced"));
        Assert.Equal(ElementKind.UseCase, KindOf("Clean.Application.PlaceOrderHandler"));
        Assert.Equal(ElementKind.Dto, KindOf("Clean.Application.PlaceOrderRequest"));
        Assert.Equal(ElementKind.Repository, KindOf("Clean.Infrastructure.SqlOrderRepository"));   // implementations are repositories too; DDD006 checks where they live

        // once a context exists, the unclassified domain types are drift until classified
        Assert.Contains("drift item(s) left", await t.UpsertContext(new("Ordering", Subdomain.Core, null, ["Clean.Domain.Ordering*"], [], [], [], []), Ct));
        Assert.Contains("Model in sync", await t.SetClassification([.. suggestions.Select(s => new ClassificationEntry(s.Symbol, "Ordering", s.Kind!.Value))], Ct));
        Assert.Empty(await t.SuggestClassification(ct: Ct));
        Assert.Equal(7, ModelStore.LoadContexts(root).Single().Elements.Length);
        Assert.Equal(0, (await t.CheckArchitecture(details: true, ct: Ct)).Violations.Count(v => v.Severity == Severity.Error));
    }

    [Fact]
    public async Task Upsert_merges_by_key_and_keeps_omitted_fields()
    {
        var (t, root) = await Open("Clean");
        BoundedContext Ordering() => ModelStore.LoadContexts(root).Single(c => c.Name == "Ordering");
        var before = Ordering();
        await t.UpsertContext(new("Ordering", Relations: [new("Billing", ContextPattern.CustomerSupplier, null)]), Ct);
        await t.UpsertContext(new("Ordering", Relations: [new("Shipping", ContextPattern.Conformist, null)]), Ct);
        await t.UpsertContext(new("Ordering", Relations: [new("Billing", ContextPattern.Partnership, null)]), Ct);
        var after = Ordering();
        string J(BoundedContext c) => JsonSerializer.Serialize(c, ModelStore.Json);
        Assert.Equal(J(before with { Relations = [new("Billing", ContextPattern.Partnership, null), new("Shipping", ContextPattern.Conformist, null)] }), J(after));
        await t.UpsertContext(new("Ordering", Remove: ["Billing"]), Ct);
        Assert.Equal("Shipping", Assert.Single(Ordering().Relations).To);
        Assert.Contains("Nope", (await Assert.ThrowsAsync<McpException>(() => t.UpsertContext(new("Ordering", Remove: ["Nope"]), Ct))).Message);
        Assert.Contains("subdomain", (await Assert.ThrowsAsync<McpException>(() => t.UpsertContext(new("Fresh"), Ct))).Message);
    }

    [Fact]
    public async Task Set_classification_moves_a_type_between_contexts()
    {
        var (t, root) = await Open("Clean");
        await t.UpsertContext(new("Billing", Subdomain.Supporting, null, [], [], [], [], []), Ct);
        await t.SetClassification([new("Clean.Domain.Ordering.Money", "Billing", ElementKind.ValueObject)], Ct);
        var contexts = ModelStore.LoadContexts(root).ToDictionary(c => c.Name);
        Assert.DoesNotContain(contexts["Ordering"].Elements, e => e.Symbol.EndsWith(".Money"));
        Assert.Contains(contexts["Billing"].Elements, e => e.Symbol.EndsWith(".Money"));
    }

    [Fact]
    public async Task Aggregate_parts_cannot_be_reclassified_by_set_classification()
    {
        var (t, _) = await Open("Clean");
        var e = await Assert.ThrowsAsync<McpException>(() => t.SetClassification([new("Clean.Domain.Ordering.Order", "Ordering", ElementKind.ValueObject)], Ct));
        Assert.Contains("upsert_context", e.Message);
    }

    [Fact]
    public async Task Invalid_input_is_rejected_without_writing()
    {
        var (t, root) = await Open("Clean");
        int Files() => Directory.EnumerateFiles(Path.Combine(root, Metadata.Dir), "*", SearchOption.AllDirectories).Count();
        var before = Files();
        Assert.Contains("do not resolve", (await Assert.ThrowsAsync<McpException>(() =>
            t.UpsertContext(new("Ghost", Subdomain.Core, null, [], [], [new("No.Such.Type", ElementKind.Entity)], [], []), Ct))).Message);
        await Assert.ThrowsAsync<McpException>(() => t.UpsertContext(new("../evil", Subdomain.Core, null, [], [], [], [], []), Ct));
        await Assert.ThrowsAsync<McpException>(() => t.SetClassification([new("Clean.Domain.Ordering.Order", "Nope", ElementKind.Entity)], Ct));
        await Assert.ThrowsAsync<McpException>(() => t.SetClassification([new("No.Such.Type", "Ordering", ElementKind.Entity)], Ct));
        await Assert.ThrowsAsync<McpException>(() => t.RecordDecision("t", "maybe", "c", "d", "q", ct: Ct));
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task Decisions_are_numbered_and_slugged()
    {
        var (t, root) = await Open("Clean");
        var first = await t.RecordDecision("Use outbox for events!", "accepted", "ctx", "decision", "conseq", ["direct publish"], Ct);
        var second = await t.RecordDecision("Second", "proposed", "ctx", "decision", "conseq", ct: Ct);
        Assert.Equal((1, 2), (first.Id, second.Id));
        Assert.True(File.Exists(Path.Combine(root, Metadata.Dir, "decisions", "0001-use-outbox-for-events.json")));
        Assert.Equal(2, ((Adr[])await t.GetMetadata("decisions", Ct)).Length);
    }

    [Fact]
    public async Task Baseline_hides_known_violations_and_new_ones_still_fail()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        var total = (await t.CheckArchitecture(ct: Ct)).Count;
        Assert.True(total > 0);
        await t.BaselineViolations(ct: Ct);
        var after = await t.CheckArchitecture(ct: Ct);
        Assert.Equal((0, total), (after.Count, after.Baselined));
        Assert.Equal(total, (await t.CheckArchitecture(includeBaselined: true, ct: Ct)).Count);

        // a violation created after baselining is not covered by it
        await t.SetClassification([new("Dd.Domain.Ordering.Stray", "Ordering", ElementKind.ValueObject)], Ct);
        Assert.Contains((await t.CheckArchitecture(details: true, ct: Ct)).Violations, v => v.RuleId == "DDD003" && v.Symbol == "Dd.Domain.Ordering.Stray");
    }

    [Fact]
    public async Task Partial_baseline_keeps_other_rules()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        await t.BaselineViolations(["CA001"], Ct);
        await t.BaselineViolations(["CA002"], Ct);
        var kept = ModelStore.LoadBaseline(root);
        Assert.Contains(kept, x => x.StartsWith("CA001|"));
        Assert.Contains(kept, x => x.StartsWith("CA002|"));
        Assert.DoesNotContain((await t.CheckArchitecture(details: true, ct: Ct)).Violations, v => v.RuleId is "CA001" or "CA002");
    }

    [Fact]
    public async Task Simulate_reports_resolved_violations_without_touching_disk()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        var snapshot = File.ReadAllText(Path.Combine(root, Metadata.Dir, "contexts", "Ordering.json"));
        var result = await t.SimulateChange(new(null, [new("Ordering", Relations: [new("Billing", ContextPattern.CustomerSupplier, null)])], null), Ct);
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
        var result = await t.SimulateChange(new(null, null, [new("Clean.Application.PlaceOrderHandler", "Ordering", ElementKind.DomainEvent)]), Ct);
        Assert.Contains(result.Introduced, v => v.RuleId == "DDD004");
    }

    [Fact]
    public async Task Dependency_graph_and_describe_types()
    {
        var (t, _) = await Open("Clean");
        var g = await t.GetDependencyGraph(ct: Ct);
        Assert.Contains(g.Edges, e => e is { From: "Clean.Application", To: "Clean.Domain" });
        Assert.Equal(0, g.Nodes.Single(n => n.Name == "Clean.Domain").Instability);
        Assert.Empty(g.Cycles);
        var d = await t.DescribeTypes("Clean.Domain", ct: Ct);
        var order = d.Items.Single(i => i.Fqn == "Clean.Domain.Ordering.Order");
        Assert.True(order.HasId);
        Assert.Equal(ElementKind.AggregateRoot, order.Classification);
        Assert.Equal("Ordering", order.Context);
        Assert.Equal("Domain", order.Layer);
        Assert.Single((await t.DescribeTypes("Clean.*", page: 0, pageSize: 1, ct: Ct)).Items);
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
        Assert.Equal(3, await Cli.Create().RunAsync(["check", Fixture.Sln("Dd")], Ct));
        Assert.Equal(3, await Cli.Create().RunAsync(["validate", Fixture.Sln("Dd")], Ct));
        Assert.Equal(0, await Cli.Create().RunAsync(["check", Fixture.Sln("Clean")], Ct));
        Assert.Equal(0, await Cli.Create().RunAsync(["validate", Fixture.Sln("Clean")], Ct));
        Assert.Equal(2, await Cli.Create().RunAsync(["check", Fixture.Copy("Clean", withMetadata: false)], Ct));
    }

    [Fact]
    public async Task Cli_respects_baseline_and_fail_on()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        var sln = Path.Combine(root, "Dd.slnx");
        Assert.Equal(1, await Cli.Create().RunAsync(["check", sln], Ct));
        await t.BaselineViolations(ct: Ct);
        Assert.Equal(0, await Cli.Create().RunAsync(["check", sln, "--fail-on", "info"], Ct));
        Assert.Equal(1, await Cli.Create().RunAsync(["check", sln, "--include-baselined"], Ct));
    }
}