using System.Text.Json;
using System.Text.RegularExpressions;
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
    static readonly JsonModelStore Store = new();

    internal static async Task<(ArchTools Tools, string Root)> Open(string fixture)
    {
        var sln = Fixture.Copy(fixture);
        var tools = Fixture.Tools();
        await tools.LoadSolution(sln, Ct);
        return (tools, Path.GetDirectoryName(sln)!);
    }

    internal static void Edit(string root, string file, Func<string, string> change)
    {
        var path = Path.Combine(root, file);
        File.WriteAllText(path, change(File.ReadAllText(path)));
    }

    /// <summary>The Dd fixture ships with drift on purpose; tests that need the model-based tools repair it first.</summary>
    internal static async Task Repair(ArchTools t, string root)
    {
        Edit(root, "Dd.Domain/Billing.cs", s => Regex.Replace(s, @"\[assembly: GlossaryTerm\(""Gone"".*\n", ""));
        var status = await t.SetClassification(
            [new("Dd.Domain.Ordering.OrderManager", "Ordering", ElementKind.DomainService), new("Dd.Domain.Ordering.Stray", "Ordering", ElementKind.DomainService)], Ct);
        Assert.Contains("Model in sync", status);
    }

    static string Read(string root, string file) => File.ReadAllText(Path.Combine(root, file));

    [Fact]
    public async Task Tools_fail_clearly_before_load()
    {
        var e = await Assert.ThrowsAsync<McpException>(() => Fixture.Tools().CheckArchitecture(ct: Ct));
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
        var ca006 = await t.CheckArchitecture([Rule.NewOutsideCompositionRoot], details: true, ct: Ct);
        Assert.Equal(summary.Groups.Where(g => g.RuleId == Rule.NewOutsideCompositionRoot).Sum(g => g.Count), ca006.Violations.Length);
    }

    [Fact]
    public async Task Layer_attributes_may_disable_rules_but_not_drift_rules()
    {
        var (t, root) = await Open("Clean");
        const string file = "Clean.Domain/" + AnnotationWriter.AssemblyFile;
        Edit(root, file, s => s.Replace("Layer(\"Domain\", 0, ", "Layer(\"Domain\", 0, DisabledRules = new[] { Rule.ModelUnclassifiedType }, "));
        var fix = Assert.Single((await t.ValidateModel(Ct)).Fixes);
        Assert.Equal((Rule.ModelUnknownReference, "Domain", "edit_code"), (fix.RuleId, fix.Symbol, fix.Tool));
        Edit(root, file, s => s.Replace("ModelUnclassifiedType", "NewOutsideCompositionRoot"));
        Assert.True((await t.ValidateModel(Ct)).InSync);
    }

    [Fact]
    public async Task Context_relations_are_materialized_and_must_resolve()
    {
        var (t, root) = await Open("Clean");
        const string file = "Clean.Domain/" + AnnotationWriter.AssemblyFile;
        Edit(root, file, s => s + "[assembly: BoundedContext(\"Billing\", Subdomain.Supporting)]\n"
                                + "[assembly: ContextRelation(\"Ordering\", \"Billing\", ContextPattern.CustomerSupplier, Via = typeof(Clean.Domain.Ordering.Money))]\n");
        Assert.True((await t.ValidateModel(Ct)).InSync);
        var relation = Assert.Single(((BoundedContext)await t.GetMetadata("Ordering", Ct)).Relations);
        Assert.Equal(new Relation("Billing", ContextPattern.CustomerSupplier, "Clean.Domain.Ordering.Money"), relation);

        Edit(root, file, s => s.Replace("\"Billing\", ContextPattern", "\"Shipping\", ContextPattern").Replace("typeof(Clean.Domain.Ordering.Money)", "typeof(string)"));
        var fixes = (await t.ValidateModel(Ct)).Fixes;
        Assert.Equal([("Shipping", "edit_code"), ("System.String", "edit_code")], fixes.Select(x => (x.Symbol, x.Tool)).Order());
        Assert.All(fixes, x => Assert.Equal(Rule.ModelUnknownReference, x.RuleId));
    }

    [Fact]
    public async Task Init_writes_only_attributes_once()
    {
        var (t, root) = await Open("Clean");
        foreach (var file in Directory.EnumerateFiles(root, AnnotationWriter.AssemblyFile, SearchOption.AllDirectories)) File.Delete(file);
        await Assert.ThrowsAsync<McpException>(() => t.ValidateModel(Ct));   // no layer declared: no model yet
        Assert.Contains("Created", await t.InitMetadata(Ct));
        Assert.Equal("using Architecture;\n[assembly: Layer(\"Presentation\", 2)]\n[assembly: CompositionRoot]\n", Read(root, "Clean.Api/" + AnnotationWriter.AssemblyFile));
        Assert.Equal("using Architecture;\n[assembly: Layer(\"Domain\", 0, ForbiddenNamespaces = new[] { \"Microsoft.EntityFrameworkCore*\", \"Microsoft.AspNetCore*\" })]\n",
            Read(root, "Clean.Domain/" + AnnotationWriter.AssemblyFile));
        Assert.True((await t.ValidateModel(Ct)).InSync);
        Assert.False(Directory.Exists(Path.Combine(root, Metadata.Dir)));
        var before = Fixture.Snapshot(root);
        Assert.Contains("already exists", await t.InitMetadata(Ct));
        Assert.Equal(before, Fixture.Snapshot(root));
    }

    [Fact]
    public async Task Set_config_creates_architecture_json_with_only_the_disabled_rules()
    {
        var (t, root) = await Open("Clean");
        Assert.False(File.Exists(Store.ConfigPath(root)));
        await t.SetConfig(new([Rule.AnemicEntity]), Ct);
        using var json = JsonDocument.Parse(File.ReadAllText(Store.ConfigPath(root)));
        Assert.Equal("{\"disabledRules\":[\"AnemicEntity\"]}", JsonSerializer.Serialize(json.RootElement));
        Assert.Equal([Rule.AnemicEntity], ((Application.LayersView)await t.GetMetadata("layers", Ct)).Config.DisabledRules);
    }

    [Fact]
    public async Task Classification_flow_suggest_then_set_then_check()
    {
        var (t, root) = await Open("Clean");
        // keep the context declaration, drop every role: the code is declared but not classified yet
        foreach (var file in new[] { "Clean.Domain/Ordering.cs", "Clean.Application/PlaceOrder.cs", "Clean.Infrastructure/SqlOrderRepository.cs" })
            Edit(root, file, s => Regex.Replace(s, @"^\[(AggregateRoot|ValueObject|Dto|UseCase|Adapter)\b.*\n", "", RegexOptions.Multiline));
        Assert.False((await t.ValidateModel(Ct)).InSync);   // the context exists, so unclassified domain types are drift

        var suggestions = await t.SuggestClassification(ct: Ct);
        ElementKind? KindOf(string s) => suggestions.FirstOrDefault(x => x.Symbol == s)?.Kind;
        Assert.Equal(ElementKind.AggregateRoot, KindOf("Clean.Domain.Ordering.Order"));
        Assert.Equal(ElementKind.Repository, KindOf("Clean.Domain.Ordering.IOrderRepository"));
        Assert.Equal(ElementKind.ValueObject, KindOf("Clean.Domain.Ordering.Money"));
        Assert.Equal(ElementKind.DomainEvent, KindOf("Clean.Domain.Ordering.OrderPlaced"));
        Assert.Equal(ElementKind.UseCase, KindOf("Clean.Application.PlaceOrderHandler"));
        Assert.Equal(ElementKind.Dto, KindOf("Clean.Application.PlaceOrderRequest"));
        Assert.Equal(ElementKind.Repository, KindOf("Clean.Infrastructure.SqlOrderRepository"));   // implementations are repositories too; RepositoryMisplaced checks where they live

        Assert.Contains("Model in sync", await t.SetClassification([.. suggestions.Select(s => new ClassificationEntry(s.Symbol, "Ordering", s.Kind!.Value))], Ct));
        Assert.Empty(await t.SuggestClassification(ct: Ct));
        // the context is inferred from the namespace in Clean.Domain; elsewhere it has to be named
        Assert.Contains("[ValueObject]\npublic record Money", Read(root, "Clean.Domain/Ordering.cs"));
        Assert.Contains("[UseCase(\"Ordering\")]\npublic class PlaceOrderHandler", Read(root, "Clean.Application/PlaceOrder.cs"));
        Assert.Contains("using Architecture;", Read(root, "Clean.Application/PlaceOrder.cs"));
        var ordering = (BoundedContext)await t.GetMetadata("Ordering", Ct);
        Assert.Equal((1, 6), (ordering.Aggregates.Length, ordering.Elements.Length));
        Assert.Equal(0, (await t.CheckArchitecture(details: true, ct: Ct)).Violations.Count(v => v.Severity == Severity.Error));
    }

    [Fact]
    public async Task Set_classification_moves_a_type_between_contexts()
    {
        var (t, root) = await Open("Clean");
        Edit(root, "Clean.Domain/Ordering.cs", s => s.Replace("namespace Clean.Domain.Ordering;",
            "[assembly: BoundedContext(\"Billing\", Subdomain.Supporting)]\n\nnamespace Clean.Domain.Ordering;"));
        await t.SetClassification([new("Clean.Domain.Ordering.Money", "Billing", ElementKind.ValueObject)], Ct);
        Assert.Contains("[ValueObject(\"Billing\")]\npublic record Money", Read(root, "Clean.Domain/Ordering.cs"));
        Assert.DoesNotContain("[ValueObject]\n", Read(root, "Clean.Domain/Ordering.cs"));
        Assert.DoesNotContain(((BoundedContext)await t.GetMetadata("Ordering", Ct)).Elements, e => e.Symbol.EndsWith(".Money"));
        Assert.Contains(((BoundedContext)await t.GetMetadata("Billing", Ct)).Elements, e => e.Symbol.EndsWith(".Money"));
    }

    [Fact]
    public async Task Aggregate_parts_cannot_be_reclassified_by_set_classification()
    {
        var (t, _) = await Open("Clean");
        var e = await Assert.ThrowsAsync<McpException>(() => t.SetClassification([new("Clean.Domain.Ordering.Order", "Ordering", ElementKind.ValueObject)], Ct));
        Assert.Contains("[AggregateRoot]", e.Message);
    }

    [Fact]
    public async Task Invalid_input_is_rejected_without_writing()
    {
        var (t, root) = await Open("Clean");
        var before = Fixture.Snapshot(root);
        Assert.Contains("BoundedContext", (await Assert.ThrowsAsync<McpException>(() =>
            t.SetClassification([new("Clean.Domain.Ordering.Money", "Nope", ElementKind.ValueObject)], Ct))).Message);
        await Assert.ThrowsAsync<McpException>(() => t.SetClassification([new("No.Such.Type", "Ordering", ElementKind.Entity)], Ct));
        await Assert.ThrowsAsync<McpException>(() => t.RecordDecision("t", "maybe", "c", "d", "q", ct: Ct));
        Assert.Equal(before, Fixture.Snapshot(root));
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
    public async Task Baseline_writes_accept_attributes_and_new_violations_still_fail()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        var total = (await t.CheckArchitecture(ct: Ct)).Count;
        Assert.True(total > 0);
        await t.BaselineViolations(ct: Ct);
        var after = await t.CheckArchitecture(ct: Ct);
        Assert.Equal((0, total), (after.Count, after.Baselined));
        Assert.Equal(total, (await t.CheckArchitecture(includeBaselined: true, ct: Ct)).Count);
        Assert.Contains("[AcceptViolation(Rule.ValueObjectWithoutValueSemantics)]\npublic class Money", Read(root, "Dd.Domain/Ordering.cs"));
        Assert.Contains("[assembly: AcceptViolation(Rule.DependencyPointsOutward)]", Read(root, "Dd.Application/" + AnnotationWriter.AssemblyFile));

        // a violation created after baselining is not covered by it
        await t.SetClassification([new("Dd.Domain.Ordering.Stray", "Ordering", ElementKind.ValueObject)], Ct);
        Assert.Contains((await t.CheckArchitecture(details: true, ct: Ct)).Violations, v => v.RuleId == Rule.ValueObjectWithoutValueSemantics && v.Symbol == "Dd.Domain.Ordering.Stray");
    }

    [Fact]
    public async Task Partial_baseline_keeps_other_rules()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        await t.BaselineViolations([Rule.DependencyPointsOutward], Ct);
        await t.BaselineViolations([Rule.FrameworkInInnerLayer], Ct);
        var accepted = (await t.CheckArchitecture(includeBaselined: true, details: true, ct: Ct)).Violations.Length
                       - (await t.CheckArchitecture(details: true, ct: Ct)).Violations.Length;
        Assert.True(accepted >= 2);
        Assert.DoesNotContain((await t.CheckArchitecture(details: true, ct: Ct)).Violations, v => v.RuleId is Rule.DependencyPointsOutward or Rule.FrameworkInInnerLayer);
        Assert.Contains((await t.CheckArchitecture(details: true, ct: Ct)).Violations, v => v.RuleId == Rule.ValueObjectWithoutValueSemantics);
    }

    [Fact]
    public async Task Stale_accepts_are_reported_and_removed_by_baseline()
    {
        var (t, root) = await Open("Clean");
        var ordering = Read(root, "Clean.Domain/Ordering.cs");
        // an accept for a rule that cannot fire on a value object, and a project-level accept for a rule that does not fire
        Edit(root, "Clean.Domain/Ordering.cs", s => s.Replace("[ValueObject]\npublic record Money", "[AcceptViolation(Rule.AnemicEntity)]\n[ValueObject]\npublic record Money"));
        var generated = Path.Combine(root, "Clean.Domain", AnnotationWriter.AssemblyFile);
        var layer = File.ReadAllText(generated);
        File.AppendAllText(generated, "[assembly: AcceptViolation(Rule.DependencyPointsOutward)]\n");

        var stale = (await t.CheckArchitecture(details: true, ct: Ct)).Violations;
        Assert.All(stale, v => Assert.Equal((Rule.StaleAccept, Severity.Warning), (v.RuleId, v.Severity)));
        Assert.Equal([("Clean.Domain/ArchitectureAnnotations.cs", 3, "Clean.Domain"), ("Clean.Domain/Ordering.cs", 7, "Clean.Domain.Ordering.Money")],
            stale.Select(v => (v.File, v.Line, v.Symbol)).Order());

        Assert.Contains("Removed 2 stale", await t.BaselineViolations(ct: Ct));
        Assert.Equal(ordering, Read(root, "Clean.Domain/Ordering.cs"));
        Assert.Equal(layer, File.ReadAllText(generated));
        Assert.Empty((await t.CheckArchitecture(details: true, ct: Ct)).Violations);
    }

    [Fact]
    public async Task Fixing_an_accepted_violation_leaves_a_stale_accept_until_rebaselined()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        await t.BaselineViolations(ct: Ct);
        Edit(root, "Dd.Domain/Ordering.cs", s => s.Replace("public class Money { public decimal Amount { get; set; } }", "public record Money(decimal Amount);"));

        var v = Assert.Single((await t.CheckArchitecture(details: true, ct: Ct)).Violations);
        Assert.Equal((Rule.StaleAccept, "Dd.Domain.Ordering.Money"), (v.RuleId, v.Symbol));
        Assert.Contains("[AcceptViolation(Rule.ValueObjectWithoutValueSemantics)]", v.Message);

        Assert.Contains("Removed 1 stale and added 0", await t.BaselineViolations([Rule.ValueObjectWithoutValueSemantics], Ct));
        Assert.DoesNotContain("AcceptViolation(Rule.ValueObjectWithoutValueSemantics)]\n[ValueObject]\npublic record Money", Read(root, "Dd.Domain/Ordering.cs"));
        Assert.Contains("[ValueObject]\npublic record Money", Read(root, "Dd.Domain/Ordering.cs"));
        Assert.Empty((await t.CheckArchitecture(details: true, ct: Ct)).Violations);
    }

    [Fact]
    public async Task Simulate_reports_resolved_violations_without_touching_disk()
    {
        var (t, root) = await Open("Dd");
        await Repair(t, root);
        var snapshot = Fixture.Snapshot(root);
        var result = await t.SimulateChange(new(null, [new("Ordering", Relations: [new("Billing", ContextPattern.CustomerSupplier, null)])], null), Ct);
        Assert.Contains(result.Resolved, v => v.RuleId == Rule.UndeclaredContextDependency);
        Assert.Empty(result.Introduced);
        Assert.True(result.After.DomainDrivenDesign >= result.Before.DomainDrivenDesign);
        Assert.Equal(snapshot, Fixture.Snapshot(root));
    }

    [Fact]
    public async Task Simulate_can_introduce_violations()
    {
        var (t, _) = await Open("Clean");
        // calling the use case a domain event makes DomainEventNotAFact fire (not named in past tense)
        var result = await t.SimulateChange(new(null, null, [new("Clean.Application.PlaceOrderHandler", "Ordering", ElementKind.DomainEvent)]), Ct);
        Assert.Contains(result.Introduced, v => v.RuleId == Rule.DomainEventNotAFact);
    }

    [Fact]
    public async Task Dependency_graph_and_describe_types()
    {
        var (t, _) = await Open("Clean");
        var g = await t.GetDependencyGraph(ct: Ct);
        Assert.Contains(g.Edges, e => e is { From: "Clean.Application", To: "Clean.Domain" });
        Assert.DoesNotContain(g.Nodes, n => n.Name == "Architecture.Attributes");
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
        Assert.All(Rules.Catalogue, r => Assert.Contains(r.Id.ToString(), ArchResources.Rules()));
        using var schema = JsonDocument.Parse(ArchResources.Schema());
        Assert.Equal(2, schema.RootElement.EnumerateObject().Count());
        Assert.Contains("disabledRules", ArchResources.Schema());
        Assert.DoesNotContain("forbiddenNamespaces", ArchResources.Schema(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contextMap", ArchResources.Schema(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cli_exit_codes()
    {
        Assert.Equal(3, await Cli.Create().RunAsync(["check", Fixture.Sln("Dd")], Ct));
        Assert.Equal(3, await Cli.Create().RunAsync(["validate", Fixture.Sln("Dd")], Ct));
        Assert.Equal(0, await Cli.Create().RunAsync(["check", Fixture.Sln("Clean")], Ct));
        Assert.Equal(0, await Cli.Create().RunAsync(["validate", Fixture.Sln("Clean")], Ct));
        var unlayered = Fixture.Copy("Clean");
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(unlayered)!, AnnotationWriter.AssemblyFile, SearchOption.AllDirectories)) File.Delete(file);
        Assert.Equal(2, await Cli.Create().RunAsync(["check", unlayered], Ct));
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
