using Core;
using Infrastructure;
using ModelContextProtocol;
using Xunit;

namespace Tests;

/// <summary>The model must always describe the code: edits are picked up, drift blocks the model-based tools until repaired.</summary>
public class SyncTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static void Edit(string root, string file, Func<string, string> change)
    {
        var path = Path.Combine(root, file);
        File.WriteAllText(path, change(File.ReadAllText(path)));
    }

    [Fact]
    public async Task Code_edits_are_seen_without_reloading()
    {
        var (t, root) = await ToolTests.Open("Clean");
        Assert.Empty((await t.CheckArchitecture(details: true, ct: Ct)).Violations);
        // Money becomes a mutable class: DDD003 must appear on the very next call
        Edit(root, "Clean.Domain/Ordering.cs", s => s.Replace("public record Money(decimal Amount, string Currency);",
            "public class Money { public decimal Amount { get; set; } public string Currency { get; set; } = \"\"; }"));
        Assert.Contains((await t.CheckArchitecture(details: true, ct: Ct)).Violations, v => v.RuleId == "DDD003");
    }

    [Fact]
    public async Task Moved_type_blocks_until_renamed_in_the_model()
    {
        var (t, root) = await ToolTests.Open("Clean");
        Edit(root, "Clean.Domain/Ordering.cs", s => s.Replace("public record Money(decimal Amount, string Currency);", ""));
        File.WriteAllText(Path.Combine(root, "Clean.Domain/Ordering.cs"),
            File.ReadAllText(Path.Combine(root, "Clean.Domain/Ordering.cs")).Replace("namespace Clean.Domain.Ordering;", "using Clean.Domain.Pricing;\nnamespace Clean.Domain.Ordering;"));
        File.WriteAllText(Path.Combine(root, "Clean.Domain/Pricing.cs"), "namespace Clean.Domain.Pricing;\npublic record Money(decimal Amount, string Currency);\n");

        var e = await Assert.ThrowsAsync<McpException>(() => t.CheckArchitecture(ct: Ct));
        Assert.StartsWith("MODEL OUT OF SYNC", e.Message);
        Assert.Contains("Clean.Domain.Pricing.Money", e.Message);
        Assert.Contains("call rename_symbols", e.Message);
        Assert.Contains("do not edit the model files by hand", e.Message);

        var fix = Assert.Single((await t.ValidateModel(Ct)).Fixes);
        Assert.Equal(("rename_symbols", 0.9), (fix.Tool, fix.Candidates[0].Confidence));
        Assert.Contains("Model in sync", await t.RenameSymbols([new("Clean.Domain.Ordering.Money", "Clean.Domain.Pricing.Money")], Ct));
        Assert.Empty((await t.CheckArchitecture(details: true, ct: Ct)).Violations);
    }

    [Fact]
    public async Task Renamed_type_is_recognised_by_its_shape()
    {
        var (t, root) = await ToolTests.Open("Clean");
        await t.ValidateModel(Ct);
        Edit(root, "Clean.Domain/Ordering.cs", s => s.Replace("OrderPlaced", "OrderSubmitted"));
        var v = await t.ValidateModel(Ct);
        Assert.False(v.InSync);
        var fix = v.Fixes.Single(x => x.Symbol == "Clean.Domain.Ordering.OrderPlaced");
        Assert.Contains(fix.Candidates, c => c.Symbol == "Clean.Domain.Ordering.OrderSubmitted");
        await t.RenameSymbols([new("Clean.Domain.Ordering.OrderPlaced", "Clean.Domain.Ordering.OrderSubmitted")], Ct);
        Assert.True((await t.ValidateModel(Ct)).InSync);
    }

    [Fact]
    public async Task New_domain_file_reloads_and_must_be_classified()
    {
        var (t, root) = await ToolTests.Open("Clean");
        File.WriteAllText(Path.Combine(root, "Clean.Domain/Discount.cs"), "namespace Clean.Domain.Ordering;\npublic record Discount(decimal Percent);\n");
        var v = await t.ValidateModel(Ct);
        var fix = Assert.Single(v.Fixes);
        Assert.Equal(("META002", "set_classification", ElementKind.ValueObject), (fix.RuleId, fix.Tool, fix.Suggestion?.Kind));
        await Assert.ThrowsAsync<McpException>(() => t.GetDependencyGraph(ct: Ct));
        // repair tools keep working while out of sync
        Assert.NotEmpty((await t.DescribeTypes("Clean.Domain", ct: Ct)).Items);
        Assert.Contains("Model in sync", await t.SetClassification([new("Clean.Domain.Ordering.Discount", "Ordering", ElementKind.ValueObject)], Ct));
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
        Assert.Equal(("META003", "set_config"), (fix.RuleId, fix.Tool));
        var cfg = ModelStore.Load(root)!;
        var status = await t.SetConfig(cfg with { Layers = [.. cfg.Layers, new Layer("Reporting", 2, ["*.Reporting"])] }, Ct);
        Assert.Contains("Model in sync", status);
        await t.CheckArchitecture(ct: Ct);
    }

    [Fact]
    public async Task Rename_symbols_validates_both_sides()
    {
        var (t, root) = await ToolTests.Open("Clean");
        var before = File.ReadAllText(Path.Combine(root, Metadata.Dir, "contexts", "Ordering.json"));
        await Assert.ThrowsAsync<McpException>(() => t.RenameSymbols([new("Clean.Domain.Ordering.Money", "Clean.Nowhere.Money")], Ct));
        await Assert.ThrowsAsync<McpException>(() => t.RenameSymbols([new("Not.In.Model", "Clean.Domain.Ordering.Money")], Ct));
        Assert.Equal(before, File.ReadAllText(Path.Combine(root, Metadata.Dir, "contexts", "Ordering.json")));
    }
}