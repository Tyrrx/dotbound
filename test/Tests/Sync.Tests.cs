using Core;
using Infrastructure;
using ModelContextProtocol;
using Xunit;

namespace Tests;

/// <summary>The model must always describe the code: edits are picked up, drift blocks the model-based tools until repaired.</summary>
public class SyncTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static void Edit(string root, string file, Func<string, string> change) => ToolTests.Edit(root, file, change);

    [Fact]
    public async Task Code_edits_are_seen_without_reloading()
    {
        var (t, root) = await ToolTests.Open("Clean");
        Assert.Empty((await t.CheckArchitecture(details: true, ct: Ct)).Violations);
        // Money becomes a mutable class: ValueObjectWithoutValueSemantics must appear on the very next call
        Edit(root, "Clean.Domain/Ordering.cs", s => s.Replace("public record Money(decimal Amount, string Currency);",
            "public class Money { public decimal Amount { get; set; } public string Currency { get; set; } = \"\"; }"));
        Assert.Contains((await t.CheckArchitecture(details: true, ct: Ct)).Violations, v => v.RuleId == Rule.ValueObjectWithoutValueSemantics);
    }

    [Fact]
    public async Task Renamed_type_stays_in_sync()
    {
        // typeof follows the rename, so the model needs no repair
        var (t, root) = await ToolTests.Open("Clean");
        Edit(root, "Clean.Domain/Ordering.cs", s => s.Replace("OrderPlaced", "OrderSubmitted"));
        Assert.True((await t.ValidateModel(Ct)).InSync);
        var ordering = (BoundedContext)await t.GetMetadata("Ordering", Ct);
        Assert.Equal(["Clean.Domain.Ordering.OrderSubmitted"], Assert.Single(ordering.Aggregates).Events);
        Assert.Empty((await t.CheckArchitecture(details: true, ct: Ct)).Violations);
    }

    [Fact]
    public async Task Unknown_context_name_blocks_until_the_attribute_is_fixed()
    {
        var (t, root) = await ToolTests.Open("Clean");
        Edit(root, "Clean.Application/PlaceOrder.cs", s => s.Replace("[UseCase(\"Ordering\")]", "[UseCase(\"Shipping\")]"));

        var e = await Assert.ThrowsAsync<McpException>(() => t.CheckArchitecture(ct: Ct));
        Assert.StartsWith("MODEL OUT OF SYNC", e.Message);
        Assert.Contains("edit the attribute at Clean.Application/PlaceOrder.cs:", e.Message);

        var fix = Assert.Single((await t.ValidateModel(Ct)).Fixes);
        Assert.Equal((Rule.ModelUnknownReference, Validate.EditCode), (fix.RuleId, fix.Tool));
        Edit(root, "Clean.Application/PlaceOrder.cs", s => s.Replace("[UseCase(\"Shipping\")]", "[UseCase(\"Ordering\")]"));
        Assert.Empty((await t.CheckArchitecture(details: true, ct: Ct)).Violations);
    }

    [Fact]
    public async Task Type_without_inferable_context_is_drift()
    {
        var (t, root) = await ToolTests.Open("Clean");
        Edit(root, "Clean.Application/PlaceOrder.cs", s => s.Replace("[UseCase(\"Ordering\")]", "[UseCase]"));
        var fix = Assert.Single((await t.ValidateModel(Ct)).Fixes);
        Assert.Equal((Rule.ModelUnknownReference, "Clean.Application.PlaceOrderHandler"), (fix.RuleId, fix.Symbol));
        Assert.Contains("Cannot tell which bounded context", fix.Problem);
    }

    [Fact]
    public async Task New_domain_file_reloads_and_must_be_classified()
    {
        var (t, root) = await ToolTests.Open("Clean");
        File.WriteAllText(Path.Combine(root, "Clean.Domain/Discount.cs"), "namespace Clean.Domain.Ordering;\npublic record Discount(decimal Percent);\n");
        var v = await t.ValidateModel(Ct);
        var fix = Assert.Single(v.Fixes);
        Assert.Equal((Rule.ModelUnclassifiedType, "set_classification", ElementKind.ValueObject), (fix.RuleId, fix.Tool, fix.Suggestion?.Kind));
        await Assert.ThrowsAsync<McpException>(() => t.GetDependencyGraph(ct: Ct));
        // repair tools keep working while out of sync
        Assert.NotEmpty((await t.DescribeTypes("Clean.Domain", ct: Ct)).Items);
        Assert.Contains("Model in sync", await t.SetClassification([new("Clean.Domain.Ordering.Discount", "Ordering", ElementKind.ValueObject)], Ct));
        Assert.Equal("using Dotbound;\nnamespace Clean.Domain.Ordering;\n[ValueObject]\npublic record Discount(decimal Percent);\n",
            File.ReadAllText(Path.Combine(root, "Clean.Domain/Discount.cs")));
        await t.GetDependencyGraph(ct: Ct);
    }

    [Fact]
    public async Task New_project_without_layer_blocks_until_configured()
    {
        var (t, root) = await ToolTests.Open("Clean");
        Directory.CreateDirectory(Path.Combine(root, "Clean.Reporting"));
        File.Copy(Path.Combine(root, "Clean.Domain/Clean.Domain.csproj"), Path.Combine(root, "Clean.Reporting/Clean.Reporting.csproj"));
        File.WriteAllText(Path.Combine(root, "Clean.Reporting/Report.cs"), "namespace Clean.Reporting;\npublic class Report { }\n");
        Edit(root, "Clean.slnx", s => s.Replace("</Solution>", "  <Project Path=\"Clean.Reporting/Clean.Reporting.csproj\" />\n</Solution>"));

        var fix = Assert.Single((await t.ValidateModel(Ct)).Fixes);
        Assert.Equal((Rule.ModelUnlayeredProject, "edit_code", "Clean.Reporting/ArchitectureAnnotations.cs"), (fix.RuleId, fix.Tool, fix.At));
        File.WriteAllText(Path.Combine(root, fix.At!), "using Dotbound;\n[assembly: Layer(\"Reporting\", 2)]\n");
        Assert.True((await t.ValidateModel(Ct)).InSync);
        await t.CheckArchitecture(ct: Ct);
    }

    [Fact]
    public async Task Layer_attribute_outside_the_Dotbound_namespace_is_ignored()
    {
        var (t, root) = await ToolTests.Open("Clean");
        Directory.CreateDirectory(Path.Combine(root, "Clean.Reporting"));
        File.Copy(Path.Combine(root, "Clean.Domain/Clean.Domain.csproj"), Path.Combine(root, "Clean.Reporting/Clean.Reporting.csproj"));
        File.WriteAllText(Path.Combine(root, "Clean.Reporting/OldLayer.cs"), """
            namespace Architecture;
            [System.AttributeUsage(System.AttributeTargets.Assembly)]
            public sealed class LayerAttribute : System.Attribute { public LayerAttribute(string name, int ring) { } }
            """);
        File.WriteAllText(Path.Combine(root, "Clean.Reporting/ArchitectureAnnotations.cs"), "using Architecture;\n[assembly: Layer(\"Reporting\", 2)]\n");
        Edit(root, "Clean.slnx", s => s.Replace("</Solution>", "  <Project Path=\"Clean.Reporting/Clean.Reporting.csproj\" />\n</Solution>"));

        var fix = Assert.Single((await t.ValidateModel(Ct)).Fixes);
        Assert.Equal((Rule.ModelUnlayeredProject, "Clean.Reporting/ArchitectureAnnotations.cs"), (fix.RuleId, fix.At));
    }
}
