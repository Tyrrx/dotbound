namespace Core;

public sealed record Candidate(string Symbol, string Reason, double Confidence);
/// <param name="At">file:line of the attribute to edit when <see cref="Tool"/> is <see cref="Validate.EditCode"/>.</param>
public sealed record DriftFix(Rule RuleId, string Symbol, string Problem, string Tool, Candidate[] Candidates, Suggestion? Suggestion, string? At = null);
public sealed record ValidationResult(bool InSync, Violation[] Drift, DriftFix[] Fixes, string Instructions);

/// <summary>Compares the model with the code and proposes how to repair it.</summary>
public static class Validate
{
    /// <summary>The <see cref="DriftFix.Tool"/> for drift that only a code edit can repair: the attribute at <see cref="DriftFix.At"/>.</summary>
    public const string EditCode = "edit_code";

    public static ValidationResult Run(Facts f, Model m, bool forCli = false)
    {
        var drift = Rules.Drift(f, m);
        var fixes = drift.Select(v => Fix(f, m, v)).ToList();
        return new(drift.Count == 0, [.. drift], [.. fixes], Message(fixes, forCli));
    }

    static DriftFix Fix(Facts f, Model m, Violation v) => v.RuleId switch
    {
        Rule.ModelUnknownReference when v.File?.EndsWith("architecture.json") == true => new(v.RuleId, v.Symbol, v.Message, "set_config", [], null),
        Rule.ModelUnknownReference => new(v.RuleId, v.Symbol, v.Message, EditCode, [], null, $"{v.File}:{v.Line}"),
        Rule.ModelUnclassifiedType => new(v.RuleId, v.Symbol, v.Message, "set_classification", [],
            Suggest.For(f, m, v.Symbol, includeClassified: false).FirstOrDefault(s => s.Symbol == v.Symbol)),
        _ => new(v.RuleId, v.Symbol, v.Message, EditCode,
        [.. m.Layers.Where(l => v.Symbol.Contains(l.Name, StringComparison.OrdinalIgnoreCase))
            .Select(l => new Candidate(l.Name, "project name contains the layer name", 0.6))], null, v.File),
    };

    public static string Message(IReadOnlyList<DriftFix> fixes, bool forCli, int max = 10)
    {
        if (fixes.Count == 0) return "Model in sync with the code.";
        var lines = new List<string>
        {
            "MODEL OUT OF SYNC: the architecture model no longer matches the code.",
            forCli
                ? "Repair it before doing anything else (attributes in the code, architecture.json via the dotnet-architecture MCP tools):"
                : "Repair it before doing anything else (attributes in the code, architecture.json via this server's tools):",
        };
        lines.AddRange(fixes.Take(max).Select(x => $"- {x.RuleId} {Describe(x)}"));
        if (fixes.Count > max) lines.Add($"(+{fixes.Count - max} more: call validate_model)");
        lines.Add(forCli ? "Then run validate again." : "Then retry this call.");
        return string.Join("\n", lines);
    }

    /// <summary>"problem (hint) -> repair step" for one drift item.</summary>
    public static string Describe(DriftFix x)
    {
        var hint = x.Candidates.FirstOrDefault() is { } c ? $" (candidate: {c.Symbol}, {c.Reason})"
            : x.Suggestion is { Kind: { } k } ? $" (suggested: {k})" : "";
        return $"{x.Problem}{hint} -> " + (x.Tool == EditCode ? $"edit the attribute at {x.At}" : $"call {x.Tool}");
    }
}